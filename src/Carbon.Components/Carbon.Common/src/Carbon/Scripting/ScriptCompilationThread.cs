using System;
using System.CodeDom.Compiler;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Carbon.Base;
using Carbon.Components;
using Carbon.Core;
using Carbon.Extensions;
using Carbon.Generator;
using Carbon.Pooling;
using Carbon.Profiler;
using Facepunch;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace Carbon.Jobs;

/// <summary>
/// Compiles plugin sources with Roslyn on a worker thread: applies source transformers, generates the
/// InternalCallHook partial, emits and loads the assembly, then indexes hooks and plugin references.
/// </summary>
public class ScriptCompilationThread : BaseThreadedJob
{
	/// <summary>
	/// Rewrites a plugin source file before it gets parsed. Returning null keeps the content as is.
	/// The same input has to give the same output, because what a plugin compiled to is kept between restarts.
	/// </summary>
	public delegate string SourceTransformer(SourceFile source, string content, CSharpParseOptions options);

	/// <summary>
	/// Source rewriters applied to every plugin, in order. Runs on the compiler thread, so keep them thread-safe.
	/// Used by compatibility packages to translate foreign plugin APIs.
	/// </summary>
	public static List<SourceTransformer> SourceTransformers { get; } = new();

	/// <summary>Extra preprocessor symbols every plugin compiles with.</summary>
	public static HashSet<string> ConditionalSymbols { get; } = new();

	/// <summary>Whether a source may use RUST_/CARBON_ version conditionals (see <see cref="HookCaller.HandleVersionConditionals"/>).</summary>
	internal static bool HasVersionConditionals(string content)
	{
		return !string.IsNullOrEmpty(content) &&
		       (content.IndexOf("_ABV_", StringComparison.Ordinal) >= 0 ||
		        content.IndexOf("_BLW_", StringComparison.Ordinal) >= 0 ||
		        content.IndexOf("_IS_", StringComparison.Ordinal) >= 0);
	}

	public SourceFile InitialSource => Sources != null && Sources.Count > 0 ? Sources[0] : null;
	public List<SourceFile> Sources;
	public string[] References;
	public string[] Requires;
	public string InternalCallHookSource;
	public bool IsExtension;
	public bool IsCompileTestMode;
	public bool IsCompileSuccess;
	public List<string> Usings = new();
	public Dictionary<Type, List<uint>> Hooks = new();
	public Dictionary<Type, List<HookMethodAttribute>> HookMethods = new();
	public Dictionary<Type, List<PluginReferenceAttribute>> PluginReferences = new();
	public TimeSpan CompileTime;
	public TimeSpan InternalCallHookGenTime;
	public Assembly Assembly;
	public List<CompilerException> Exceptions = new();
	public List<CompilerException> Warnings = new();

	private const string _internalCallHookPattern = @"override object InternalCallHook";
	private static readonly SyntaxToken _partialKeyword = SyntaxFactory.Token(
		SyntaxFactory.TriviaList(SyntaxFactory.Space), SyntaxKind.PartialKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space));
	private Stopwatch _stopwatch;
	private List<ClassDeclarationSyntax> ClassList = new();
	private static EmitOptions _emitOptions = new(debugInformationFormat: DebugInformationFormat.Embedded);
	private static ConcurrentDictionary<string, byte[]> _compilationCache = new();
	private static ConcurrentDictionary<string, byte[]> _extensionCompilationCache = new();
	private static Dictionary<string, PortableExecutableReference> _referenceCache = new();
	private static readonly HashSet<string> _missingBootReferences = new();
	private static readonly Dictionary<string, PortableExecutableReference> _extensionReferenceCache = new(
		PathEx.PathComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
	private static readonly Dictionary<string, (byte[] raw, PortableExecutableReference reference)> _moduleReferenceCache = new();
	private static readonly string[] _libraryDirectories =
	[
		Defines.GetLibFolder(),
		Defines.GetManagedFolder(),
		Defines.GetRustManagedFolder(),
		Defines.GetManagedModulesFolder(),
		Defines.GetPackagesFolder(),
		Defines.GetExtensionsFolder()
	];

	private static byte[] _getPlugin(string name)
	{
		name = name.Replace(" ", string.Empty);

		return _compilationCache.TryGetValue(name, out var plugin) ? plugin : null;
	}
	private static byte[] _getExtensionPlugin(string name)
	{
		return _extensionCompilationCache.TryGetValue(name, out var extension) ? extension : null;
	}
	private static void _overridePlugin(string name, byte[] pluginAssembly)
	{
		name = name.Replace(" ", "");

		if (pluginAssembly == null) return;

		var plugin = _getPlugin(name);
		if (plugin == null)
		{
			try { _compilationCache.AddOrUpdate(name, pluginAssembly, (a, v) => pluginAssembly); } catch { }
			return;
		}

		Array.Clear(plugin, 0, plugin.Length);
		try { _compilationCache[name] = pluginAssembly; } catch { }
	}
	private static void _overrideExtensionPlugin(string name, byte[] pluginAssembly)
	{
		if (pluginAssembly == null) return;

		var plugin = _getExtensionPlugin(name);
		if (plugin == null)
		{
			try { _extensionCompilationCache.AddOrUpdate(name, pluginAssembly, (a, v) => pluginAssembly); } catch { }
			return;
		}

		Array.Clear(plugin, 0, plugin.Length);
		try { _extensionCompilationCache[name] = pluginAssembly; } catch { }
	}
	internal static void _clearExtensionPlugin(string name)
	{
		if (_extensionCompilationCache.ContainsKey(name)) _extensionCompilationCache.TryRemove(name, out _);
		if (_extensionReferenceCache.ContainsKey(name)) _extensionReferenceCache.Remove(name);
	}
	private static PortableExecutableReference _getModuleReference(string path, byte[] raw)
	{
		lock (_moduleReferenceCache)
		{
			if (_moduleReferenceCache.TryGetValue(path, out var cached) && ReferenceEquals(cached.raw, raw))
			{
				return cached.reference;
			}

			using var mem = new MemoryStream(raw);
			var reference = MetadataReference.CreateFromStream(mem);
			_moduleReferenceCache[path] = (raw, reference);
			return reference;
		}
	}
	internal static void _injectPatchedReferences()
	{
		foreach (var assembly in Community.Runtime.Config.Publicizer.PublicizedAssemblies)
		{
			var correctedName = assembly.Replace(".dll", string.Empty);
			using var stream = new MemoryStream(Carbon.PatchedAssemblies.AssemblyCache[correctedName]);
			_referenceCache[correctedName] = PortableExecutableReference.CreateFromStream(stream);
		}
	}
	private static void _injectReference(string id, string name, List<MetadataReference> references, string[] directories, bool direct = false, bool allowCache = true)
	{
		if (allowCache && _referenceCache.TryGetValue(name, out var reference))
		{
			references.Add(reference);
		}
		else if (Community.IsServerInitialized || !_missingBootReferences.Contains(name))
		{
			var raw = (byte[])null;

			if (direct)
			{
				var found = false;
				foreach (var directory in directories)
				{
					foreach (var file in OsEx.Folder.GetFilesWithExtension(directory, "dll"))
					{
						if (!file.Contains(name))
						{
							continue;
						}
						raw = OsEx.File.ReadBytes(file);
						found = true;
						break;
					}

					if (found) break;
				}
			}
			else
			{
				raw = Community.Runtime.AssemblyEx.Read(name, directories);
			}

			if (raw == null)
			{
				_missingBootReferences.Add(name);
				return;
			}

			using var mem = new MemoryStream(raw);
			var processedReference = MetadataReference.CreateFromStream(mem);
			references.Add(processedReference);
			_referenceCache[name] = processedReference;
		}
	}
	private static void _injectExtensionReference(string name, List<MetadataReference> references)
	{
		if (_extensionReferenceCache.TryGetValue(name, out var reference))
		{
			references.Add(reference);
		}
		else
		{
			var raw = Community.Runtime.AssemblyEx.Read(name, _libraryDirectories);
			if (raw == null)
			{
				return;
			}

			using var mem = new MemoryStream(raw);
			var processedReference = MetadataReference.CreateFromStream(mem);

			references.Add(processedReference);
			_extensionReferenceCache.Add(name, processedReference);
		}
	}
	/// <summary>What every plugin compiles against: Rust, Carbon, packages, modules and extensions. Only on the main thread.</summary>
	internal static List<MetadataReference> GetSharedReferences(string id)
	{
		var references = new List<MetadataReference>();

#if FERRITE
		references.AddRange(FerriteCompilation.References.Values);
#else
		_injectReference(id, "0Harmony", references, _libraryDirectories, true);
#endif

		foreach (var item in Community.Runtime.AssemblyEx.RefWhitelist)
		{
#if FERRITE
			if (FerriteCompilation.References.ContainsKey(item))
			{
				continue;
			}
#endif

			try
			{
				_injectReference(id, item, references, _libraryDirectories);
			}
			catch (Exception ex)
			{
				Logger.Debug(id, $"Error loading common reference '{item}': {ex}", 4);
			}
		}

		if (Community.Runtime.Config.Compiler.EnableProxy)
		{
			foreach (var item in Community.Runtime.AssemblyEx.RefProxy)
			{
				try
				{
					_injectReference(id, item, references, _libraryDirectories);
				}
				catch (Exception ex)
				{
					Logger.Debug(id, $"Error loading proxy reference '{item}': {ex}", 4);
				}
			}
		}

		// Packages expose their API to plugins (e.g. compatibility layers)
		foreach (var package in Directory.GetFiles(Defines.GetPackagesFolder(), "*.dll"))
		{
			try
			{
				_injectReference(id, Path.GetFileNameWithoutExtension(package), references, _libraryDirectories);
			}
			catch (Exception ex)
			{
				Logger.Debug(id, $"Error loading package reference '{package}': {ex}", 4);
			}
		}

		foreach (var item in Community.Runtime.AssemblyEx.Modules.Loaded)
		{
			try
			{
				var name = Path.GetFileName(item.Value.Key);
				var processedReference = _getModuleReference(item.Value.Key, item.Value.Value);

				references.Add(processedReference);
				_referenceCache[name] = processedReference;
			}
			catch (Exception ex)
			{
				Logger.Debug(id, $"Error loading module reference '{item}': {ex}", 4);
			}
		}

		foreach (var item in Community.Runtime.AssemblyEx.Extensions.Loaded)
		{
			try
			{
				_injectExtensionReference(Path.GetFileName(item.Value.Key), references);
			}
			catch (Exception ex)
			{
				Logger.Debug(id, $"Error loading extension reference '{item}': {ex}", 4);
			}
		}

		return references;
	}
	/// <summary>Adds what the '// Reference:' lines of a plugin ask for. Only on the main thread.</summary>
	internal static void AddRequestedReferences(List<MetadataReference> references, IEnumerable<string> requested, List<string> missing, string fileName)
	{
		foreach (var reference in requested)
		{
			try
			{
				if (_referenceCache.ContainsKey(reference))
				{
					continue;
				}

				var extensionFile = Path.Combine(Defines.GetExtensionsFolder(), $"{reference}.dll");
				if (OsEx.File.Exists(extensionFile))
				{
					if (!_extensionReferenceCache.TryGetValue(Path.GetFileName(extensionFile), out var loaded) || !references.Contains(loaded))
					{
						_injectExtensionReference(extensionFile, references);
					}
					continue;
				}

				var libFile = Path.Combine(Defines.GetLibFolder(), $"{reference}.dll");
				if (OsEx.File.Exists(libFile))
				{
					_injectReference(reference, libFile, references, _libraryDirectories);
					continue;
				}

				var managedFile = Defines.GetRustAssemblyFile($"{reference}.dll");
				if (OsEx.File.Exists(managedFile))
				{
#if FERRITE
					if (AssemblyContexts.ReferencesUnity(managedFile))
					{
						Logger.Warn($" '{reference}' was built for Unity: keep it in '{Defines.GetLibFolder()}'. In the server's bin, anything that loads it before Carbon gets it unadapted");
					}
#endif
					_injectReference(reference, managedFile, references, _libraryDirectories);
					continue;
				}

				missing.Add(reference);
			}
			catch (Exception exception)
			{
				Logger.Error($"Failed loading reference for '{fileName}': {reference}", exception);
			}
		}
	}

	/// <summary>The compiled plugin a '// Requires:' line asks for, or null while it isn't there.</summary>
	internal static byte[] GetCompiledPlugin(string name)
	{
		return _getPlugin(name);
	}

	/// <summary>The preprocessor symbols a plugin compiles with, apart from the ones that compare versions.</summary>
	internal static void AddConditionals(List<string> conditionals, string pluginFile)
	{
		try
		{
			conditionals.AddRange(Community.Runtime.Config.Compiler.ConditionalCompilationSymbols);
		}
		catch (Exception ex)
		{
			Logger.Error($"Failed referencing conditional compilation symbols", ex);
		}
		conditionals.AddRange(ConditionalSymbols);

#if WIN
		conditionals.Add("WIN");
#else
		conditionals.Add("UNIX");
#endif

#if MINIMAL
		conditionals.Add("MINIMAL");
#endif

#if RUST_STAGING
		conditionals.Add("RUST_STAGING");
#elif RUST_RELEASE
		conditionals.Add("RUST_RELEASE");
#elif RUST_AUX01
		conditionals.Add("RUST_AUX01");
#elif RUST_AUX02
		conditionals.Add("RUST_AUX02");
#elif RUST_AUX03
		conditionals.Add("RUST_AUX03");
#elif RUST_AUX04
		conditionals.Add("RUST_AUX04");
#elif EXPERIMENTAL
		conditionals.Add("EXPERIMENTAL");
#endif

		if (Carbon.Components.Modifier.Active.HasPlugin(Path.GetFileNameWithoutExtension(pluginFile)))
		{
			conditionals.Add("MODIFIERS_PATCHED");
		}
	}

	/// <summary>
	/// Rewrites the sources to what gets compiled, and answers with the options to parse them with. Lines stay where they are.
	/// Quiet is for text someone is still typing.
	/// </summary>
	internal static CSharpParseOptions PrepareSources(List<SourceFile> sources, List<string> conditionals, string pluginName, out bool hasMessages, bool isQuiet = false)
	{
		hasMessages = false;

#if FERRITE
		conditionals.AddRange(FerriteCompilation.Defines.Where(x => !conditionals.Contains(x)));

		foreach (var source in sources)
		{
			if (!string.IsNullOrEmpty(source.Content))
			{
				source.Content = FerriteCompilation.Fix(source.FileName, source.Content, conditionals, pluginName, ref hasMessages, isQuiet);
			}
		}
#endif

		var parseOptions = new CSharpParseOptions(LanguageVersion.Preview)
			.WithPreprocessorSymbols(conditionals);

		if (SourceTransformers.Count > 0)
		{
			foreach (var source in sources)
			{
				source.Batch = sources;

				// Version conditionals must be known up front, or transformers skip the code they enable
				if (HasVersionConditionals(source.Content))
				{
					HookCaller.HandleVersionConditionals(CSharpSyntaxTree.ParseText(source.Content, parseOptions).GetCompilationUnitRoot(), conditionals);
				}
			}

			parseOptions = parseOptions.WithPreprocessorSymbols(conditionals);
		}

		foreach (var transformer in SourceTransformers)
		{
			foreach (var source in sources)
			{
				if (string.IsNullOrEmpty(source.Content))
				{
					continue;
				}

				try
				{
					source.Content = transformer(source, source.Content, parseOptions) ?? source.Content;
				}
				catch (Exception ex)
				{
					hasMessages = true;

					if (!isQuiet)
					{
						Logger.Error($"Source transformer failed on '{source.FileName}'", ex);
					}
				}
			}
		}

		return parseOptions;
	}

	static ScriptCompilationThread()
	{
		InternalCallHook.AssemblyFiles = () =>
		{
			var folder = Defines.GetRustManagedFolder();
			var files = Directory.GetFiles(folder, "*.dll");

			// Ferrite keeps .NET itself in a subfolder
			return (files.Select(x => Defines.GetRustAssemblyFile(Path.GetFileName(x))).ToArray(),
				Directory.GetFiles(folder, "*.dll", SearchOption.AllDirectories).Except(files).ToArray());
		};
		Services.Events.Subscribe(CarbonEvent.OnServerInitialized, _ => CompiledPlugins.RemoveUnused());
	}

	public class CompilerException : Exception
	{
		public string FilePath;
		public CompilerError Error;

		public CompilerException(string filePath, CompilerError error)
		{
			FilePath = filePath;
			Error = error;
		}

		public override string ToString()
		{
			return $"{Error.ErrorText}\n ({FilePath} {Error.Column} line {Error.Line})";
		}
	}

	private List<MetadataReference> references;
	private bool _isBoot;
	private bool _hasMessages;

	public override void Start()
	{
		if (IsAborted)
		{
			IsDone = true;
			return;
		}

		IsCompileTestMode = Community.Runtime?.Config?.Compiler?.CompileTestMode ?? false;

		references = GetSharedReferences(Path.GetFileNameWithoutExtension(InitialSource.FilePath));

		foreach (var require in Requires)
		{
			try
			{
				var requiredPlugin = _getPlugin(require);

				using var dllStream = new MemoryStream(requiredPlugin);
				references.Add(MetadataReference.CreateFromStream(dllStream));
			}
			catch (Exception exception)
			{
				Logger.Error($"Failed loading required plugin for '{InitialSource.ContextFileName}': {require}", exception);
			}
		}

		var missingReferences = Pool.Get<List<string>>();
		AddRequestedReferences(references, References, missingReferences, InitialSource.ContextFileName);

		if (missingReferences.Count > 0)
		{
			foreach (var reference in missingReferences)
			{
				Logger.Warn($" Couldn't find reference '{reference}' for '{(!string.IsNullOrEmpty(InitialSource.ContextFilePath) ? Path.GetFileNameWithoutExtension(InitialSource.ContextFilePath) : "<unknown>")}'");
			}
		}

		Pool.FreeUnmanaged(ref missingReferences);

		_isBoot = !Community.IsServerInitialized;
		base.Start();
	}
	protected override void StartThread()
	{
		if (Community.IsServerInitialized)
		{
			base.StartThread();
			return;
		}

		CompilerThreads.Queue(stop =>
		{
			using (stop.Register(Abort))
			{
				Run();
			}
		});
	}

	public override void ThreadFunction()
	{
		if (IsAborted || Sources.TrueForAll(x => string.IsNullOrEmpty(x.Content)))
		{
			Dispose();
			return;
		}

		var conditionals = (List<string>)null;

		try
		{
			Exceptions.Clear();
			Warnings.Clear();

			conditionals = Pool.Get<List<string>>();

			_stopwatch = Pool.Get<Stopwatch>();

			AddConditionals(conditionals, InitialSource.ContextFilePath);

			var key = CompiledPlugins.IsEnabled ? CompiledPlugins.GetKey(Sources, conditionals, references) : null;

			_stopwatch.Start();

			var name = InitialSource.ContextFileName;

			if (!_isBoot || !CompiledPlugins.TryRead(name, key, this, out var assembly))
			{
				assembly = Compile(conditionals);

				if (!IsAborted)
				{
					CompiledPlugins.Write(name, key, this, assembly, _hasMessages);
				}
			}

			if (IsAborted)
			{
				Dispose();
				return;
			}

			IsCompileSuccess = assembly != null;

			if (IsCompileSuccess)
			{
				LoadAssembly(assembly);
			}

			CompileTime = _stopwatch.Elapsed;

			// Belt-and-braces: never reflect over the compiled types in compile-test mode. Walking them would
			// resolve the plugin's type graph (and any type initializers hanging off it) inside our AppDomain.
			if (IsCompileTestMode || Assembly == null) return;

			IndexTypes();

			if (Exceptions.Count > 0) throw null;
		}
		catch (Exception ex)
		{
			Logger.Error($"Threading compilation failed for '{InitialSource?.ContextFilePath}'", ex);
			var source = InitialSource;
			Community.Runtime.Scheduler.NextFrame(() => Analytics.plugin_native_compile_fail(source, ex));
		}
		finally
		{
			references?.Clear();
			references = null;

			if (conditionals != null)
			{
				Pool.FreeUnmanaged(ref conditionals);
			}

			if (_stopwatch != null)
			{
				_stopwatch.Reset();
				Pool.FreeUnsafe(ref _stopwatch);
			}
		}
	}

	private byte[] Compile(List<string> conditionals)
	{
		var trees = Pool.Get<List<SyntaxTree>>();

		try
		{
			string pdbFilename =
#if DEBUG
				Debugger.IsAttached
					? (string.IsNullOrEmpty(Community.Runtime.Config.Debugging.ScriptDebuggingOrigin)
						? InitialSource.ContextFilePath
						: Path.Combine(Community.Runtime.Config.Debugging.ScriptDebuggingOrigin, InitialSource.ContextFileName))
					: InitialSource.ContextFileName;
#else
				InitialSource.ContextFileName;
#endif

			var parseOptions = PrepareSources(Sources, conditionals, InitialSource.ContextFileName ?? InitialSource.FileName, out _hasMessages);

			var containsInternalCallHookOverride = Sources.Any(x =>
				!string.IsNullOrEmpty(x.Content) && x.Content.IndexOf(_internalCallHookPattern, StringComparison.Ordinal) >= 0);

			var foundPluginClass = false;
			var sourceTrees = new List<SyntaxTree>(Sources.Count);

			foreach (var source in Sources)
			{
				var tree = CSharpSyntaxTree.ParseText(
					source.Content, options: parseOptions, source.FilePath, Encoding.UTF8);
				var root = tree.GetCompilationUnitRoot();

				if (HasVersionConditionals(source.Content))
				{
					var conditionalCount = conditionals.Count;

					HookCaller.HandleVersionConditionals(root, conditionals);

					if (conditionals.Count != conditionalCount)
					{
						parseOptions = parseOptions.WithPreprocessorSymbols(conditionals);
						tree = CSharpSyntaxTree.ParseText(
							source.Content, options: parseOptions, source.FilePath, Encoding.UTF8);
						root = tree.GetCompilationUnitRoot();
					}
				}

				sourceTrees.Add(tree);

				if (InternalCallHook.FindPluginInfo(root, out var @namespace, out _, out _, ClassList))
				{
					foundPluginClass = true;

					var @class = ClassList[0];

					if (!@class.Modifiers.Any(x => x.IsKind(SyntaxKind.PartialKeyword)))
					{
						root = root.WithMembers(root.Members.Replace(@namespace, @namespace.WithMembers(
							@namespace.Members.Replace(@class, @class.AddModifiers(_partialKeyword)))));

						// Syntax errors only come out in the same order and place from a real parse
						tree = root.ContainsDiagnostics
							? CSharpSyntaxTree.ParseText(root.ToFullString(), options: parseOptions, source.FilePath, Encoding.UTF8)
							: CSharpSyntaxTree.Create(root, parseOptions, source.FilePath, Encoding.UTF8);
					}

					trees.Insert(0, tree);
				}
				else
				{
					trees.Add(tree);
				}

				InternalCallHook.AddFileUsings(root, Usings);
			}

			if (!containsInternalCallHookOverride && foundPluginClass)
			{
				_stopwatch.Restart();

				var completeBody = sourceTrees.Count == 1
					? sourceTrees[0]
					: CSharpSyntaxTree.ParseText(
						Sources.Select(x => x.Content).ToString("\n"), options: parseOptions, pdbFilename, Encoding.UTF8);

				InternalCallHook.GeneratePartial(completeBody.GetCompilationUnitRoot(), out var partialTree, parseOptions,
					pdbFilename, ClassList, Defines.GetScriptDebugFolder(), Usings, references, sourceTrees);

				InternalCallHookGenTime = _stopwatch.Elapsed;

				if (partialTree != null)
				{
#if DEBUG
					InternalCallHookSource = partialTree.NormalizeWhitespace().ToFullString();
#endif
					trees.Add(partialTree.SyntaxTree);
				}
			}

			ScriptCompilerPolyfills.InjectMissingPolyfills(trees, references, parseOptions);

			var options = new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				optimizationLevel:
#if DEBUG
				Debugger.IsAttached ? OptimizationLevel.Debug : OptimizationLevel.Release,
#else
				OptimizationLevel.Release,
#endif
				deterministic: true, warningLevel: 4,
				allowUnsafe: true, concurrentBuild: false
			);

			_stopwatch.Restart();

			if (IsAborted)
			{
				return null;
			}

			var compilation = CSharpCompilation.Create($"Script.{InitialSource.FileName}.{Guid.NewGuid():N}", trees, references, options);

			using (var dllStream = new MemoryStream())
			{
				EmitResult emit;

				try
				{
					emit = compilation.Emit(dllStream, options: _emitOptions, cancellationToken: CancellationToken);
				}
				catch (OperationCanceledException)
				{
					return null;
				}

				var errors = Pool.Get<List<string>>();
				var warnings = Pool.Get<List<string>>();

				foreach (var error in emit.Diagnostics)
				{
					if (errors.Contains(error.Id) || warnings.Contains(error.Id))
					{
						continue;
					}

					var span = error.Location.GetMappedLineSpan().Span;

					var filePath = error?.Location?.SourceTree?.FilePath;
					var fileName = Path.GetFileNameWithoutExtension(filePath);

					switch (error.Severity)
					{
						case DiagnosticSeverity.Error:
							errors.Add(error.Id);
							Exceptions.Add(new CompilerException(filePath,
								new CompilerError(fileName, span.Start.Line + 1, span.Start.Character + 1, error.Id,
									error.GetMessage(CultureInfo.InvariantCulture))));

							break;

						case DiagnosticSeverity.Warning:
							if (error.GetMessage(CultureInfo.InvariantCulture).Contains("Assuming assembly reference"))
								continue;

							errors.Add(error.Id);
							Warnings.Add(new CompilerException(filePath,
								new CompilerError(fileName, span.Start.Line + 1, span.Start.Character + 1, error.Id,
									error.GetMessage(CultureInfo.InvariantCulture))));
							break;
					}
				}

				Pool.FreeUnmanaged(ref errors);
				Pool.FreeUnmanaged(ref warnings);

				return emit.Success ? dllStream.ToArray() : null;
			}
		}
		finally
		{
			Pool.FreeUnmanaged(ref trees);
			ClassList.Clear();
		}
	}

	private void LoadAssembly(byte[] assembly)
	{
		var published = false;

		lock (_abortHandle)
		{
			if (!IsAborted)
			{
				published = true;

				if (IsExtension)
				{
					_overrideExtensionPlugin(InitialSource.ContextFilePath, assembly);
				}

				_overridePlugin(Path.GetFileNameWithoutExtension(InitialSource.ContextFilePath), assembly);
			}
		}

		if (!published)
		{
			return;
		}

		if (IsCompileTestMode)
		{
			// Compile-test mode: the emitted IL must never reach the AppDomain, so no Assembly.Load,
			// no profiler attachment and no registration in Carbon's assembly database. The bytes cached
			// above are exclusively consumed as Roslyn metadata references (for '// Requires:' chains),
			// and reading metadata never executes any of the compiled code.
			Assembly = null;
			return;
		}

#if FERRITE
		var profiledName = Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(InitialSource.ContextFileName)
			? InitialSource.FileName
			: InitialSource.ContextFileName);
		Assembly = AssemblyContexts.LoadPlugin(MonoProfiler.Instrument(MonoProfilerConfig.ProfileTypes.Plugin, profiledName, assembly),
			Path.GetFileNameWithoutExtension(InitialSource.FileName));
#else
		Assembly = Assembly.Load(assembly);
#endif

		try
		{
			var name = Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(InitialSource.ContextFileName)
				? InitialSource.FileName
				: InitialSource.ContextFileName);

			var isProfiled = MonoProfiler.TryStartProfileFor(MonoProfilerConfig.ProfileTypes.Plugin, Assembly, name, true);

			lock (_abortHandle)
			{
				if (!IsAborted)
				{
					Assemblies.Plugins.Update(name, Assembly, string.IsNullOrEmpty(InitialSource.ContextFilePath) ? InitialSource.FilePath : InitialSource.ContextFilePath, isProfiled);
				}
			}
		}
		catch (Exception ex)
		{
			Logger.Error($"Couldn't cache assembly in Carbon's global database", ex);
		}
	}

	private void IndexTypes()
	{
		foreach (var type in Assembly.GetTypes())
		{
			if (!ModLoader.IsPluginType(type))
			{
				continue;
			}

			var hooks = new List<uint>();
			var hookMethods = new List<HookMethodAttribute>();
			var pluginReferences = new List<PluginReferenceAttribute>();
			Hooks.Add(type, hooks);
			HookMethods.Add(type, hookMethods);
			PluginReferences.Add(type, pluginReferences);

			foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance |
			                                       BindingFlags.NonPublic))
			{
				if (Community.Runtime.HookManager.IsHook(method.Name))
				{
					var hash = HookStringPool.Hash(method.Name);

					if (!hooks.Contains(hash) && !InternalCallHook.HasRefLikeSignature(method)) hooks.Add(hash);
				}
				else
				{
					var attribute = method.GetCustomAttribute<HookMethodAttribute>();
					if (attribute == null || InternalCallHook.HasRefLikeSignature(method)) continue;

					attribute.Method = method;
					hookMethods.Add(attribute);
				}
			}

			foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic |
			                                     BindingFlags.Public))
			{
				var attribute = field.GetCustomAttribute<PluginReferenceAttribute>();
				if (attribute == null) continue;

				attribute.Field = field;
				pluginReferences.Add(attribute);
			}
		}
	}

	public override void Dispose()
	{
		ClassList?.Clear();

		Exceptions?.Clear();
		Warnings?.Clear();

		Hooks?.Clear();
		HookMethods?.Clear();
		PluginReferences?.Clear();

		ClassList = null;
		Hooks = null;
		HookMethods = null;
		PluginReferences = null;
		Exceptions = null;
		Warnings = null;
		InternalCallHookSource = null;
	}
}
