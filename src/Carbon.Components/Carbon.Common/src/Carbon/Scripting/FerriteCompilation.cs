#if FERRITE
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Ferrite.Mods;
using Microsoft.CodeAnalysis;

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

	private static readonly System.Text.RegularExpressions.Regex UnityImport = new(@"^([ \t]*using[ \t]+UnityEngine[ \t]*;)", System.Text.RegularExpressions.RegexOptions.Multiline);

	public static string Fix(string fileName, string text, IEnumerable<string> defines, string pluginName)
	{
		try
		{
			var fix = ModFix.FixSource(fileName, text, new SourceFixOptions { Defines = defines.Distinct().ToList() });

			foreach (var finding in fix.Left)
			{
				Logger.Warn($"[{pluginName}] {finding}");
			}

			// Per file rather than ModFix.GlobalUsings, which clashes in files that never imported UnityEngine (Oxide.Core.Random)
			return UnityImport.Replace(fix.Text, "$1 using Ferrite;");
		}
		catch (Exception ex)
		{
			Logger.Error($"[{pluginName}] Ferrite's source fix failed; compiling the file as it is", ex);
			return text;
		}
	}
}
#endif
