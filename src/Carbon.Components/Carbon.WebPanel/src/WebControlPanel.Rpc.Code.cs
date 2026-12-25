using System.Collections.Concurrent;
using System.Text;
using Carbon.Jobs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Carbon;

/// <summary>
/// Helps with writing C# in the files of the Control Panel: errors while typing, what can come next, what something is and where it comes from.
/// It sees a file the way it would get compiled as a plugin, with the same assemblies. Nothing here runs or changes anything.
/// The panel sends only what changed in a text since it last asked, and everything slow happens on threads of its own.
/// The other part is app/tools/control-panel/files/code/ in the Carbon.Documentation repository.
/// </summary>
public static partial class WebControlPanel
{
	/// <summary>In UTF-8. Rust reads anything over 4 MB as empty.</summary>
	private const int MaxCodeLength = 2 * 1024 * 1024;
	private const int MaxCodeDocuments = 20;
	/// <summary>Seconds until assemblies that were added get noticed.</summary>
	private const float CodeReferencesLast = 30f;
	/// <summary>Seconds after the last question until the memory is given back.</summary>
	private const float CodeLasts = 300f;

	private const int MaxWaitingCode = 100;

	/// <summary>Typing fast asks faster than there are answers, so only a few get worked out at once.</summary>
	private static readonly WorkQueue codeWork = new("Carbon.WebPanel.Code", Math.Min(3, Math.Max(1, Environment.ProcessorCount / 2)), MaxWaitingCode);

	/// <summary>Only add at the end, the panel knows them by their number.</summary>
	private enum CodeStatus
	{
		Ok,
		/// <summary>This isn't the text the changes are for. The panel sends all of it.</summary>
		NeedsText,
		/// <summary>The text changed again before the answer was ready.</summary>
		Outdated,
		Failed
	}

	private enum DefinitionKinds
	{
		None,
		Here,
		File,
		Assembly
	}

	private sealed class CodeDocument
	{
		public string File;
		public string Text;
		public int Version;
		public float LastUsed;
		public string Requested;
		public float RequestedTime;
		public CSharpCompilation Base;
		public Task<ScriptAnalysis> Analysis;
		public CancellationTokenSource Changed = new();
	}

	private struct CodeAnswer<T>
	{
		public CodeStatus Status;
		public string Problem;
		public T Value;
	}

	private struct CodeDefinition
	{
		public DefinitionKinds Kind;
		public ScriptAnalysis.Definition Place;
		public string Code;
	}

	/// <summary>What is open, by the number of the connection and then the path.</summary>
	private static readonly Dictionary<int, Dictionary<string, CodeDocument>> codeDocuments = [];
	/// <summary>Those that get required, by name. The threads here look up their files.</summary>
	private static readonly ConcurrentDictionary<string, (byte[] raw, MetadataReference reference, string assembly, string file)> codePlugins = new(StringComparer.OrdinalIgnoreCase);
	private static List<MetadataReference> codeReferences;
	private static CSharpCompilation codeBase;
	private static ScriptDocumentation codeDocumentation;
	private static ScriptDecompiler codeDecompiler;
	private static float codeReferencesTime;
	private static float codeLastUsed;

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_CodeProblems(BridgeRead read)
	{
		if (!OpenCode(read, out var document, out var ticket))
		{
			return;
		}
		AnswerCode(read, document, ticket, (analysis, changed) => analysis.FindProblems(changed), (write, problems) =>
		{
			write.WriteObject(problems.Count);
			foreach (var problem in problems)
			{
				write.WriteObject(problem.Start);
				write.WriteObject(problem.End);
				write.WriteObject(problem.IsError);
				write.WriteObject(problem.Id);
				write.WriteObject(problem.Message);
				write.WriteObject(problem.Namespaces.Length);
				foreach (var space in problem.Namespaces)
				{
					write.WriteObject(space);
				}
			}
		});
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_CodeSuggestions(BridgeRead read)
	{
		if (!OpenCode(read, out var document, out var ticket))
		{
			return;
		}
		var position = read.Int32();
		AnswerCode(read, document, ticket, (analysis, changed) => analysis.Suggest(position, changed), (write, suggestions) =>
		{
			write.WriteObject(suggestions.Start);
			write.WriteObject(suggestions.InsertStart);
			write.WriteObject(suggestions.IsCut);
			write.WriteObject(suggestions.IsOpen);
			write.WriteObject(suggestions.IsInType);
			write.WriteObject(suggestions.Items.Count);
			foreach (var item in suggestions.Items)
			{
				write.WriteObject(item.Label);
				write.WriteObject((int)item.Kind);
				write.WriteObject(item.Parameters);
				write.WriteObject(item.Type);
				write.WriteObject(item.Overloads);
				write.WriteObject(item.IsObsolete);
				write.WriteObject(item.Insert ?? string.Empty);
			}
		});
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_CodeDescription(BridgeRead read)
	{
		if (!OpenCode(read, out var document, out var ticket))
		{
			return;
		}
		var position = read.Int32();
		AnswerCode(read, document, ticket, (analysis, _) => analysis.Describe(position), (write, description) =>
		{
			write.WriteObject(description != null);
			if (description == null)
			{
				return;
			}
			write.WriteObject(description.Start);
			write.WriteObject(description.End);
			write.WriteObject((int)description.Kind);
			write.WriteObject(description.Code);
			write.WriteObject(description.Summary);
			write.WriteObject(description.Obsolete != null);
			write.WriteObject(description.Obsolete ?? string.Empty);
			write.WriteObject(description.Assembly);
			write.WriteObject(description.Overloads);
		});
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_CodeSignatures(BridgeRead read)
	{
		if (!OpenCode(read, out var document, out var ticket))
		{
			return;
		}
		var position = read.Int32();
		AnswerCode(read, document, ticket, (analysis, _) => analysis.FindSignatures(position), (write, signatures) =>
		{
			write.WriteObject(signatures != null);
			if (signatures == null)
			{
				return;
			}
			write.WriteObject(signatures.Start);
			write.WriteObject(signatures.Active);
			write.WriteObject(signatures.ActiveParameter);
			write.WriteObject(signatures.Items.Count);
			foreach (var item in signatures.Items)
			{
				write.WriteObject(item.Before);
				write.WriteObject(item.Parameters.Length);
				foreach (var parameter in item.Parameters)
				{
					write.WriteObject(parameter);
				}
				write.WriteObject(item.After);
				write.WriteObject(item.Summary);
			}
		});
	}

	/// <summary>Where it is written down. For something from the game or Carbon that is its code, made from the assembly.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_CodeDefinition(BridgeRead read)
	{
		if (!OpenCode(read, out var document, out var ticket))
		{
			return;
		}
		var position = read.Int32();
		var decompiler = codeDecompiler ??= new ScriptDecompiler(GetCodeFolders());
		var compilation = codeBase;
		var documentation = codeDocumentation;
		AnswerCode(read, document, ticket, (analysis, changed) =>
		{
			var place = analysis.FindDefinition(position);
			if (place?.Member != null && FindInPlugin(compilation ?? codeBase, documentation ?? codeDocumentation, place.Member, changed) is { } source)
			{
				place = source;
			}
			var definition = new CodeDefinition { Place = place };
			if (place?.Member != null)
			{
				definition.Code = decompiler.Decompile(place.Member, ReadCodeAssembly);
				definition.Kind = definition.Code == null ? DefinitionKinds.None : DefinitionKinds.Assembly;
			}
			else if (place != null)
			{
				definition.Kind = place.File == null ? DefinitionKinds.Here : DefinitionKinds.File;
			}
			return definition;
		}, (write, definition) =>
		{
			write.WriteObject((int)definition.Kind);
			switch (definition.Kind)
			{
				case DefinitionKinds.Here:
					write.WriteObject(definition.Place.Position);
					break;
				case DefinitionKinds.File:
					write.WriteObject(GetCodePath(definition.Place.File));
					write.WriteObject(definition.Place.Line);
					write.WriteObject(definition.Place.Column);
					break;
				case DefinitionKinds.Assembly:
					write.WriteObject(definition.Place.Member.Name);
					write.WriteObject(ScriptAnalysis.GetPluginName(definition.Place.Member.Assembly) ?? definition.Place.Member.Assembly);
					write.WriteObject(definition.Code);
					break;
			}
		});
	}

	/// <summary>Everywhere the plugin uses something. Renaming is this and then changing the text.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_CodeReferences(BridgeRead read)
	{
		if (!OpenCode(read, out var document, out var ticket))
		{
			return;
		}
		var position = read.Int32();
		AnswerCode(read, document, ticket, (analysis, changed) => analysis.FindReferences(position, changed), (write, references) =>
		{
			write.WriteObject(references != null);
			if (references == null)
			{
				return;
			}
			write.WriteObject(references.Name);
			write.WriteObject(references.CanRename);
			write.WriteObject(references.Items.Count);
			foreach (var item in references.Items)
			{
				write.WriteObject(item.File == null ? string.Empty : GetCodePath(item.File));
				write.WriteObject(item.Start);
				write.WriteObject(item.Length);
				write.WriteObject(item.Line);
				write.WriteObject(item.Column);
				write.WriteObject(item.Text);
			}
		});
	}

	/// <summary>The lines of usings that can go.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.FilesView)]
	private static void RPC_CodeUnusedUsings(BridgeRead read)
	{
		if (!OpenCode(read, out var document, out var ticket))
		{
			return;
		}
		AnswerCode(read, document, ticket, (analysis, changed) => analysis.FindUnusedUsings(changed), (write, lines) =>
		{
			write.WriteObject(lines.Count);
			foreach (var line in lines)
			{
				write.WriteObject(line);
			}
		});
	}

	// ---------- The text ----------

	/// <summary>Reads what every call starts with, and brings the text here up to date. Answers by itself when that doesn't work.</summary>
	private static bool OpenCode(BridgeRead read, out CodeDocument document, out int ticket)
	{
		document = null;
		var path = read.StringRaw(MaxFilePathLength);
		ticket = read.Int32();
		// 0 is for all of the text.
		var before = read.Int32();
		var version = read.Int32();
		var from = read.Int32();
		var to = read.Int32();
		var length = read.Int32();
		var insert = read.StringRaw(MaxCodeLength);
		codeLastUsed = Time.realtimeSinceStartup;

		if (length is < 0 or > MaxCodeLength || Encoding.UTF8.GetByteCount(insert) != length)
		{
			RefuseCode(read, ticket, CodeStatus.Failed, "This file is too large to help with.");
			return false;
		}

		if (!codeDocuments.TryGetValue(read.Connection.Id, out var documents))
		{
			codeDocuments[read.Connection.Id] = documents = [];
		}
		if (!documents.TryGetValue(path, out document))
		{
			if (before != 0)
			{
				RefuseCode(read, ticket, CodeStatus.NeedsText);
				return false;
			}
			var file = string.Empty;
			var problem = TryFiles(() => file = FindTextFile(path).FullName);
			if (problem.Length > 0)
			{
				RefuseCode(read, ticket, CodeStatus.Failed, problem);
				return false;
			}
			if (documents.Count >= MaxCodeDocuments)
			{
				var oldest = documents.OrderBy(x => x.Value.LastUsed).First();
				oldest.Value.Changed.Cancel();
				documents.Remove(oldest.Key);
			}
			documents[path] = document = new CodeDocument { File = file, Text = string.Empty };
		}
		document.LastUsed = codeLastUsed;

		if (before != 0 && document.Version != before)
		{
			RefuseCode(read, ticket, CodeStatus.NeedsText);
			return false;
		}
		if (before == 0)
		{
			from = 0;
			to = document.Text.Length;
		}
		if (from < 0 || to < from || to > document.Text.Length || document.Text.Length - (to - from) + insert.Length > MaxCodeLength)
		{
			RefuseCode(read, ticket, CodeStatus.Failed, "This file is too large to help with.");
			return false;
		}
		document.Version = version;
		if (to - from == insert.Length && string.CompareOrdinal(document.Text, from, insert, 0, insert.Length) == 0)
		{
			return true;
		}
		document.Text = from == 0 && to == document.Text.Length ? insert : document.Text.Remove(from, to - from).Insert(from, insert);
		document.Analysis = null;
		document.Changed.Cancel();
		document.Changed = new CancellationTokenSource();
		return true;
	}

	/// <summary>Forgets what a connection had open, and stops working on it.</summary>
	private static void CloseCode(int connection)
	{
		if (!codeDocuments.TryGetValue(connection, out var documents))
		{
			return;
		}
		foreach (var document in documents.Values)
		{
			document.Changed.Cancel();
		}
		codeDocuments.Remove(connection);
	}

	private static void RefuseCode(BridgeRead read, int ticket, CodeStatus status, string problem = "")
	{
		RpcResponse(read, ticket, (int)status, problem);
	}

	/// <summary>Finds something out on another thread, and answers with it.</summary>
	private static void AnswerCode<T>(BridgeRead read, CodeDocument document, int ticket, Func<ScriptAnalysis, CancellationToken, T> find, Action<BridgeWrite, T> writeResult)
	{
		if (codeWork.IsFull)
		{
			RefuseCode(read, ticket, CodeStatus.Outdated);
			return;
		}
		var changed = document.Changed.Token;
		document.Analysis ??= StartAnalysis(document, changed);
		AnswerWhenDone(read, document.Analysis.ContinueWith(analysis =>
		{
			try
			{
				changed.ThrowIfCancellationRequested();
				return new CodeAnswer<T> { Value = find(analysis.GetAwaiter().GetResult(), changed) };
			}
			catch (OperationCanceledException)
			{
				return new CodeAnswer<T> { Status = CodeStatus.Outdated };
			}
			catch (InsufficientExecutionStackException)
			{
				return new CodeAnswer<T> { Status = CodeStatus.Failed, Problem = "This file is nested too deeply to help with." };
			}
			catch (Exception ex)
			{
				Logger.Error("Failed to understand a file in the Control Panel", ex);
				return new CodeAnswer<T> { Status = CodeStatus.Failed, Problem = ex.Message };
			}
		}, CancellationToken.None, TaskContinuationOptions.DenyChildAttach, codeWork), (write, answer) =>
		{
			write.WriteObject(ticket);
			write.WriteObject((int)answer.Status);
			write.WriteObject(answer.Problem ?? string.Empty);
			if (answer.Status == CodeStatus.Ok)
			{
				writeResult(write, answer.Value);
			}
		});
	}

	// ---------- Understanding it ----------

	private static Task<ScriptAnalysis> StartAnalysis(CodeDocument document, CancellationToken changed)
	{
		var compilation = GetCodeBase(document);
		var documentation = codeDocumentation ??= new ScriptDocumentation(GetCodeFolders());
		var file = document.File;
		var text = document.Text;
		return codeWork.Run(() => Analyze(compilation, documentation, file, text, changed));
	}

	/// <summary>The same steps a plugin goes through in ScriptCompilationThread, without making anything of it.</summary>
	private static ScriptAnalysis Analyze(CSharpCompilation compilation, ScriptDocumentation documentation, string file, string text, CancellationToken changed)
	{
		changed.ThrowIfCancellationRequested();
		// In cszip_dev all files of a folder are one plugin.
		var plugin = file;
		var sources = new List<SourceFile>();
		var devFolder = Path.GetFullPath(Defines.GetZipDevFolder()) + Path.DirectorySeparatorChar;
		if (file.StartsWith(devFolder, PathEx.PathComparison) && file.IndexOf(Path.DirectorySeparatorChar, devFolder.Length) is > 0 and var end)
		{
			plugin = file.Substring(0, end);
			foreach (var other in Directory.GetFiles(plugin, "*.cs", SearchOption.AllDirectories).Where(x => !string.Equals(x, file, PathEx.PathComparison)))
			{
				sources.Add(SourceFile.FromFile(other, plugin, File.ReadAllText(other)));
			}
		}
		sources.Add(SourceFile.FromFile(file, plugin, text));
		if (sources.Exists(x => CodeDepth.IsTooDeep(x.Content ?? string.Empty)))
		{
			throw new InsufficientExecutionStackException();
		}

		var conditionals = new List<string>();
		ScriptCompilationThread.AddConditionals(conditionals, plugin);
		var options = ScriptCompilationThread.PrepareSources(sources, conditionals, Path.GetFileName(plugin), isQuiet: true);
		foreach (var source in sources.Where(x => ScriptCompilationThread.HasVersionConditionals(x.Content)))
		{
			HookCaller.HandleVersionConditionals(CSharpSyntaxTree.ParseText(source.Content, options).GetCompilationUnitRoot(), conditionals);
		}
		options = options.WithPreprocessorSymbols(conditionals);

		changed.ThrowIfCancellationRequested();
		var trees = sources.ConvertAll(x => CSharpSyntaxTree.ParseText(x.Content ?? string.Empty, options, x.FilePath, Encoding.UTF8));
		var tree = trees[trees.Count - 1];
		changed.ThrowIfCancellationRequested();
		if (trees.Exists(CodeDepth.IsTooDeep))
		{
			throw new InsufficientExecutionStackException();
		}
		ScriptCompilerPolyfills.InjectMissingPolyfills(trees, [.. compilation.References], options);
		return new ScriptAnalysis(compilation.AddSyntaxTrees(trees), tree, text, documentation.Find);
	}

	/// <summary>A compilation with only the references. What it learned about them stays for every text that gets added to it.</summary>
	private static CSharpCompilation GetCodeBase(CodeDocument document)
	{
		var now = Time.realtimeSinceStartup;
		if (codeBase == null || now - codeReferencesTime > CodeReferencesLast)
		{
			var references = ScriptCompilationThread.GetSharedReferences(nameof(WebControlPanel));
			if (codeBase == null || !references.SequenceEqual(codeReferences))
			{
				codeReferences = references;
				codeBase = CreateCodeBase(references);
			}
			codeReferencesTime = now;
		}

		ReadRequested(document.Text, out var requested, out var requires);
		if (requested.Count == 0 && requires.Count == 0)
		{
			document.Base = null;
			return codeBase;
		}
		var key = $"{string.Join("|", requested)}\n{string.Join("|", requires)}";
		if (document.Base != null && document.Requested == key && now - document.RequestedTime < CodeReferencesLast)
		{
			return document.Base;
		}

		var all = new List<MetadataReference>(codeReferences);
		foreach (var require in requires)
		{
			if (ScriptCompilationThread.GetCompiledPlugin(require) is not { } raw)
			{
				continue;
			}
			if (!codePlugins.TryGetValue(require, out var known) || known.raw != raw)
			{
				var metadata = AssemblyMetadata.CreateFromImage(raw);
				// A plugin made of several files is called after one of them, so the name of it doesn't say which it is.
				codePlugins[require] = known = (raw, metadata.GetReference(), Path.GetFileNameWithoutExtension(metadata.GetModules()[0].Name), ModLoader.FindPlugin(require)?.FilePath);
			}
			all.Add(known.reference);
		}
		ScriptCompilationThread.AddRequestedReferences(all, requested, [], Path.GetFileName(document.File));
		document.Requested = key;
		document.RequestedTime = now;
		if (document.Base == null || !all.SequenceEqual(document.Base.References))
		{
			document.Base = CreateCodeBase(all);
		}
		return document.Base;
	}

	private static CSharpCompilation CreateCodeBase(List<MetadataReference> references)
	{
		return CSharpCompilation.Create("Script.ControlPanel", null, references,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, warningLevel: 4, allowUnsafe: true, concurrentBuild: false));
	}

	/// <summary>The same lines ScriptLoader looks for.</summary>
	private static void ReadRequested(string text, out List<string> references, out List<string> requires)
	{
		references = [];
		requires = [];
		for (var i = text.IndexOf("//", StringComparison.Ordinal); i >= 0; i = text.IndexOf("//", i + 2, StringComparison.Ordinal))
		{
			if (i > 0 && text[i - 1] != '\n')
			{
				continue;
			}
			var end = text.IndexOf('\n', i);
			var line = text.Substring(i, (end < 0 ? text.Length : end) - i);
			Take(line, "Reference:", references);
			Take(line, "Requires:", requires);
		}

		static void Take(string line, string word, List<string> into)
		{
			foreach (var start in new[] { $"// {word}", $"//{word}" })
			{
				if (line.StartsWith(start, StringComparison.Ordinal))
				{
					var name = line.Substring(start.Length).Trim();
					if (name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
					{
						into.Add(name);
					}
				}
			}
		}
	}

	/// <summary>Something from another plugin is better to read in its file. Null when it isn't from one, or that has no file to open.</summary>
	private static ScriptAnalysis.Definition FindInPlugin(CSharpCompilation compilation, ScriptDocumentation documentation, ScriptAnalysis.MetadataMember member, CancellationToken changed)
	{
		if (compilation == null || documentation == null || codePlugins.Values.FirstOrDefault(x => x.assembly == member.Assembly).file is not { } file
		    || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
		{
			return null;
		}
		return Analyze(compilation, documentation, Path.GetFullPath(file), File.ReadAllText(file), changed).FindDeclaration(member);
	}

	private static string[] GetCodeFolders()
	{
		return
		[
			Defines.GetManagedFolder(),
			Defines.GetLibFolder(),
			Defines.GetPackagesFolder(),
			Defines.GetManagedModulesFolder(),
			Defines.GetExtensionsFolder(),
			Defines.GetRustManagedFolder(),
			Path.GetDirectoryName(typeof(object).Assembly.Location) ?? string.Empty
		];
	}

	/// <summary>The one plugins see. Those that Carbon patched have members in them that the file of the game doesn't.</summary>
	private static byte[] ReadCodeAssembly(string name)
	{
		if (codePlugins.FirstOrDefault(x => x.Value.assembly == name).Key is { } plugin)
		{
			return ScriptCompilationThread.GetCompiledPlugin(plugin);
		}
		if (PatchedAssemblies.AssemblyCache.TryGetValue(name, out var patched))
		{
			return patched;
		}
#if FERRITE
		if (Defines.GetRustPatchedFile(name) is { } patchedFile)
		{
			return File.ReadAllBytes(patchedFile);
		}
#endif
		var file = GetCodeFolders().Where(x => x.Length > 0).Select(x => Path.Combine(x, $"{name}.dll")).FirstOrDefault(File.Exists);
		return file == null ? null : File.ReadAllBytes(file);
	}

	private static string GetCodePath(string file)
	{
		var root = Path.GetFullPath(Defines.GetRustRootFolder()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		file = Path.GetFullPath(file);
		return (file.StartsWith(root, PathEx.PathComparison) ? file.Substring(root.Length) : file).Replace(Path.DirectorySeparatorChar, '/');
	}

	/// <summary>What it knows about all those assemblies takes a lot of memory, so it goes when nobody is writing code.</summary>
	private static void ReleaseCode()
	{
		if (codeBase == null && codeDecompiler == null || Time.realtimeSinceStartup - codeLastUsed < CodeLasts)
		{
			return;
		}
		codeBase = null;
		codeReferences = null;
		codeDocumentation = null;
		codeDecompiler = null;
		codePlugins.Clear();
		foreach (var document in codeDocuments.Values.SelectMany(x => x.Values))
		{
			document.Base = null;
			document.Analysis = null;
		}
	}
}
