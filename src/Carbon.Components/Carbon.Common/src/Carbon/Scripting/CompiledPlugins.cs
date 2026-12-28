using System.CodeDom.Compiler;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using K4os.Hash.xxHash;
using Microsoft.CodeAnalysis;
using CompilerException = Carbon.Jobs.ScriptCompilationThread.CompilerException;

namespace Carbon.Jobs;

internal static class CompiledPlugins
{
	private const int Format = 1;
	private const int HeaderSize = sizeof(ulong) * 2;
	private const string Extension = ".bin";

	private static readonly ConditionalWeakTable<MetadataReference, object> References = new();
	private static readonly HashSet<string> Used = new(StringComparer.OrdinalIgnoreCase);

	private static int _hasFailed;

	private static string Folder => Path.Combine(Defines.GetRootFolder(), "cache", "compiler");

	public static bool IsEnabled => IsConfigured && !Community.Runtime.Config.Compiler.CompileTestMode && !Debugger.IsAttached;

	private static bool IsConfigured => Community.Runtime.Config.Compiler.CacheCompiledPlugins;

	public static ulong? GetKey(List<SourceFile> sources, List<string> conditionals, List<MetadataReference> references)
	{
		try
		{
			return ComputeKey(sources, conditionals, references);
		}
		catch (Exception ex)
		{
			Logger.Debug("Couldn't tell what a plugin compiles from", ex);
			return null;
		}
	}

	private static ulong ComputeKey(List<SourceFile> sources, List<string> conditionals, List<MetadataReference> references)
	{
		var hash = new XXH64();

		Add(hash, Format);
		Add(hash, typeof(CompiledPlugins).Module.ModuleVersionId);
		Add(hash, typeof(Compilation).Module.ModuleVersionId);
		Add(hash, typeof(Microsoft.CodeAnalysis.CSharp.CSharpCompilation).Module.ModuleVersionId);
		Add(hash, Rust.Protocol.printable);
		Add(hash, Community.Runtime.Analytics.Protocol);
#if FERRITE
		Add(hash, FerriteCompilation.Version);
#endif

		foreach (var transformer in ScriptCompilationThread.SourceTransformers)
		{
			Add(hash, transformer.Method.Module.ModuleVersionId);
			Add(hash, transformer.Method.MetadataToken);
		}

		Add(hash, conditionals.Count);

		foreach (var conditional in conditionals)
		{
			Add(hash, conditional);
		}

		Add(hash, sources.Count);

		foreach (var source in sources)
		{
			Add(hash, source.ContextFileName);
			Add(hash, source.FilePath);
			Add(hash, source.FileName);
			Add(hash, source.Content);
		}

		foreach (var reference in references)
		{
			Add(hash, GetHash(reference));
		}

		return hash.Digest();
	}

	private static unsafe void Add<T>(XXH64 hash, T value) where T : unmanaged => hash.Update((byte*)&value, sizeof(T));

	private static unsafe void Add(XXH64 hash, string value)
	{
		value ??= string.Empty;
		Add(hash, value.Length);

		fixed (char* chars = value)
		{
			hash.Update((byte*)chars, value.Length * sizeof(char));
		}
	}

	private static unsafe ulong GetHash(MetadataReference reference)
	{
		lock (reference)
		{
			if (References.TryGetValue(reference, out var known))
			{
				return (ulong)known;
			}

			var assembly = (AssemblyMetadata)((PortableExecutableReference)reference).GetMetadata();
			var metadata = assembly.GetModules()[0].GetMetadataReader();

			// Strings in code don't matter to what compiles against it, and converted extensions get a new one each start
			var size = metadata.GetHeapSize(HeapIndex.UserString);
			var strings = size == 0 ? 0 : metadata.GetHeapMetadataOffset(HeapIndex.UserString);
			var rest = strings + size;

			var hash = new XXH64();
			hash.Update(metadata.MetadataPointer, strings);
			hash.Update(metadata.MetadataPointer + rest, metadata.MetadataLength - rest);

			var value = hash.Digest();
			References.Add(reference, value);
			return value;
		}
	}

	/// <summary>Only answers once per plugin, because the same assembly can't be loaded twice.</summary>
	public static bool TryRead(string plugin, ulong? key, ScriptCompilationThread job, out byte[] assembly)
	{
		assembly = null;

		if (key == null || !Use(plugin))
		{
			return false;
		}

		try
		{
			var file = GetFile(plugin);

			if (!File.Exists(file))
			{
				return false;
			}

			var data = File.ReadAllBytes(file);

			if (data.Length < HeaderSize || BitConverter.ToUInt64(data, 0) != key ||
			    BitConverter.ToUInt64(data, sizeof(ulong)) != XXH64.DigestOf(data, HeaderSize, data.Length - HeaderSize))
			{
				return false;
			}

			using var reader = new BinaryReader(new MemoryStream(data, HeaderSize, data.Length - HeaderSize));

			ReadErrors(reader, job.Exceptions);
			ReadErrors(reader, job.Warnings);

			job.InternalCallHookSource = reader.ReadBoolean() ? reader.ReadString() : null;

			var size = reader.ReadInt32();
			assembly = size == 0 ? null : reader.ReadBytes(size);
			return true;
		}
		catch (Exception ex)
		{
			job.Exceptions.Clear();
			job.Warnings.Clear();
			Logger.Debug($"Couldn't read the compiled '{plugin}'", ex);
			return false;
		}
	}

	public static void Write(string plugin, ulong? key, ScriptCompilationThread job, byte[] assembly, bool hasMessages)
	{
		if (key == null)
		{
			return;
		}

		// Without errors it wasn't the plugin that failed, and what got printed on the way isn't in the file
		var isKept = !hasMessages && (assembly != null || job.Exceptions.Count > 0);

		Use(plugin);

		try
		{
			var file = GetFile(plugin);

			if (!isKept)
			{
				if (File.Exists(file))
				{
					File.Delete(file);
				}

				return;
			}

			using var memory = new MemoryStream();
			using var writer = new BinaryWriter(memory);

			writer.Write(key.Value);
			writer.Write(0UL);

			WriteErrors(writer, job.Exceptions);
			WriteErrors(writer, job.Warnings);

			writer.Write(job.InternalCallHookSource != null);

			if (job.InternalCallHookSource != null)
			{
				writer.Write(job.InternalCallHookSource);
			}

			writer.Write(assembly?.Length ?? 0);

			if (assembly != null)
			{
				writer.Write(assembly);
			}

			var size = (int)memory.Length;
			memory.Position = sizeof(ulong);
			writer.Write(XXH64.DigestOf(memory.GetBuffer(), HeaderSize, size - HeaderSize));

			Directory.CreateDirectory(Folder);

			using var stream = File.Create(file);
			stream.Write(memory.GetBuffer(), 0, size);
		}
		catch (Exception ex)
		{
			if (Interlocked.Exchange(ref _hasFailed, 1) == 0)
			{
				Logger.Warn($"Couldn't keep the compiled '{plugin}', it compiles again on the next start: {ex.Message}");
			}
		}
	}

	public static void RemoveUnused()
	{
		// Nothing asked for its file, but all of them are still good
		if (IsConfigured && !IsEnabled)
		{
			return;
		}

		try
		{
			if (!Directory.Exists(Folder))
			{
				return;
			}

			foreach (var file in Directory.GetFiles(Folder, $"*{Extension}"))
			{
				bool isUsed;

				lock (Used)
				{
					isUsed = Used.Contains(Path.GetFileNameWithoutExtension(file));
				}

				if (!isUsed)
				{
					File.Delete(file);
				}
			}
		}
		catch (Exception ex)
		{
			Logger.Debug("Couldn't remove compiled plugins that are gone", ex);
		}
	}

	private static string GetFile(string plugin) => Path.Combine(Folder, plugin + Extension);

	private static bool Use(string plugin)
	{
		lock (Used)
		{
			return Used.Add(plugin);
		}
	}

	private static void WriteErrors(BinaryWriter writer, List<CompilerException> errors)
	{
		writer.Write(errors.Count);

		foreach (var error in errors)
		{
			writer.Write(error.FilePath != null);
			writer.Write(error.FilePath ?? string.Empty);
			writer.Write(error.Error.FileName ?? string.Empty);
			writer.Write(error.Error.Line);
			writer.Write(error.Error.Column);
			writer.Write(error.Error.ErrorNumber);
			writer.Write(error.Error.ErrorText);
		}
	}

	private static void ReadErrors(BinaryReader reader, List<CompilerException> errors)
	{
		for (var count = reader.ReadInt32(); count > 0; count--)
		{
			var hasPath = reader.ReadBoolean();
			var path = reader.ReadString();

			errors.Add(new CompilerException(hasPath ? path : null,
				new CompilerError(reader.ReadString(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadString(), reader.ReadString())));
		}
	}
}
