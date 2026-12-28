#if FERRITE
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Ferrite.Mods;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Carbon.Jobs;

public static class FerriteCompilation
{
	private static readonly object Lock = new();
	private static Dictionary<string, MetadataReference> _references;

	private static bool IsExcluded(string name)
	{
		return name.Equals(OperatingSystem.IsWindows() ? "Facepunch.Steamworks.Posix" : "Facepunch.Steamworks.Win64", StringComparison.OrdinalIgnoreCase)
		       || name.StartsWith("ferrite-", StringComparison.OrdinalIgnoreCase)
		       || name.Equals("Ferrite.Mods.Analyzers", StringComparison.OrdinalIgnoreCase)
		       || name.Equals("Ferrite.Mods.CodeFixes", StringComparison.OrdinalIgnoreCase)
		       || name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase);
	}

	public static IReadOnlyDictionary<string, MetadataReference> References
	{
		get
		{
			lock (Lock)
			{
				return _references ??= Collect();
			}
		}
	}

	private static Dictionary<string, MetadataReference> Collect()
	{
		var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
		AddFolder(files, runtime);
		// Patched copies first: the first file of a name wins
		foreach (var file in Carbon.Core.Defines.GetRustPatchedFiles())
		{
			files.TryAdd(Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file)), file);
		}
		AddFolder(files, Carbon.Core.Defines.GetRustManagedFolder());

		foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
		{
			if (assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location))
			{
				continue;
			}

			var name = assembly.GetName().Name;
			if (name.StartsWith("Ferrite", StringComparison.OrdinalIgnoreCase) && !IsExcluded(name))
			{
				files.TryAdd(name, assembly.Location);
			}
		}

		var references = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in files)
		{
			try
			{
				references[file.Key] = MetadataReference.CreateFromFile(file.Value);
			}
			catch (Exception ex)
			{
				Logger.Debug($"Not referencing '{file.Value}' ({ex.Message})");
			}
		}

		Logger.Debug($"Plugins compile against {references.Count:n0} assemblies of the server and .NET");
		return references;
	}

	private static void AddFolder(Dictionary<string, string> files, string folder)
	{
		if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
		{
			return;
		}

		foreach (var file in Directory.GetFiles(folder, "*.dll"))
		{
			var name = Path.GetFileNameWithoutExtension(file);
			if (IsExcluded(name) || files.ContainsKey(name) || !IsManaged(file))
			{
				continue;
			}

			files[name] = file;
		}
	}

	private static bool IsManaged(string file)
	{
		try
		{
			using var reader = new PEReader(File.OpenRead(file));
			return reader.HasMetadata && reader.GetMetadataReader().IsAssembly;
		}
		catch
		{
			return false;
		}
	}

	public static IReadOnlyList<string> Defines => ModFix.Defines;

	private static string _version;

	internal static string Version
	{
		get
		{
			lock (Lock)
			{
				return _version ??= GetVersion();
			}
		}
	}

	private static string GetVersion()
	{
		var version = string.Join(";", Defines);

		foreach (var file in Directory.GetFiles(Carbon.Core.Defines.GetRustManagedFolder(), "Ferrite.Mods*.dll").OrderBy(x => x, StringComparer.Ordinal))
		{
			using var reader = new PEReader(File.OpenRead(file));
			var metadata = reader.GetMetadataReader();
			version += $";{metadata.GetGuid(metadata.GetModuleDefinition().Mvid)}";
		}

		return version;
	}

	private static readonly System.Text.RegularExpressions.Regex UnityImport = new(@"^([ \t]*using[ \t]+UnityEngine[ \t]*;)", System.Text.RegularExpressions.RegexOptions.Multiline);

	public static string Fix(string fileName, string text, IEnumerable<string> defines, string pluginName, ref bool hasMessages, bool isQuiet = false)
	{
		try
		{
			var fix = ModFix.FixSource(fileName, text, new SourceFixOptions { Defines = defines.Distinct().ToList() });

			hasMessages |= fix.Left.Count > 0;

			if (!isQuiet)
			{
				foreach (var finding in fix.Left)
				{
					Logger.Warn($"[{pluginName}] {finding}");
				}
			}

			var result = fix.Text;
			var missing = fix.Changed ? text.AsSpan().Count('\n') - result.AsSpan().Count('\n') : 0;
			if (missing > 0)
			{
				result = RestoreRemovedLines(text, result, missing);
			}

			// Per file rather than ModFix.GlobalUsings, which clashes in files that never imported UnityEngine (Oxide.Core.Random)
			return UnityImport.Replace(result, "$1 using Ferrite;");
		}
		catch (Exception ex)
		{
			hasMessages = true;

			if (!isQuiet)
			{
				Logger.Error($"[{pluginName}] Ferrite's source fix failed; compiling the file as it is", ex);
			}
			return text;
		}
	}

	private static string RestoreRemovedLines(string original, string result, int missing)
	{
		// ModFix drops imports that would duplicate an existing Ferrite import.
		var before = SourceText.From(original).Lines;
		var after = SourceText.From(result);
		var padding = new List<TextChange>();
		var offset = 0;
		var start = 0;
		for (var i = 0; i < after.Lines.Count && offset < missing; i++)
		{
			var line = after.Lines[i].Span;
			var content = result.AsSpan(line.Start, line.Length);
			for (var shift = offset; shift <= missing && i + shift < before.Count; shift++)
			{
				var candidate = before[i + shift].Span;
				if (!content.SequenceEqual(original.AsSpan(candidate.Start, candidate.Length)))
				{
					continue;
				}

				if (shift != offset)
				{
					padding.Add(new TextChange(new TextSpan(start, 0), new string('\n', shift - offset)));
					offset = shift;
				}
				start = after.Lines[i].EndIncludingLineBreak;
				break;
			}
		}

		if (offset < missing)
		{
			padding.Add(new TextChange(new TextSpan(start, 0), new string('\n', missing - offset)));
		}

		return after.WithChanges(padding).ToString();
	}
}
#endif
