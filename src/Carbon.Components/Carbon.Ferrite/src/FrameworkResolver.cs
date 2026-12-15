using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Carbon.Loader;

// The server doesn't know carbon/managed: resolves Carbon's assemblies from it
public static class FrameworkResolver
{
	private static readonly object Lock = new();
	private static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase);
	private static readonly Dictionary<string, Assembly> Loaded = new(StringComparer.OrdinalIgnoreCase);
	private static readonly HashSet<string> Resolving = new(StringComparer.OrdinalIgnoreCase);
	private static bool _installed;

	public static void Install(string managedFolder)
	{
		lock (Lock)
		{
			if (_installed)
			{
				return;
			}

			_installed = true;

			string[] folders =
			[
				managedFolder,
				Path.Combine(managedFolder, "packages"),
				Path.Combine(managedFolder, "hooks"),
				Path.Combine(managedFolder, "modules"),
				Path.Combine(managedFolder, "lib")
			];

			foreach (var folder in folders.Where(Directory.Exists))
			{
				foreach (var file in Directory.EnumerateFiles(folder, "*.dll", SearchOption.AllDirectories))
				{
					// Built for Unity: Carbon adapts it (ModFix) when a plugin needs it
					if (!BuiltForUnity(file))
					{
						Files.TryAdd(Path.GetFileNameWithoutExtension(file), file);
					}
				}
			}

			AppDomain.CurrentDomain.AssemblyResolve += Resolve;
		}
	}

	private static bool BuiltForUnity(string file)
	{
		try
		{
			using var reader = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(file));
			if (!reader.HasMetadata)
			{
				return false;
			}

			var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(reader);
			return metadata.AssemblyReferences.Select(x => metadata.GetString(metadata.GetAssemblyReference(x).Name))
				.Any(x => x.StartsWith("UnityEngine", StringComparison.Ordinal) || x.StartsWith("Unity.", StringComparison.Ordinal));
		}
		catch
		{
			return false;
		}
	}

	private static Assembly Resolve(object sender, ResolveEventArgs args)
	{
		var name = new AssemblyName(args.Name).Name;
		if (string.IsNullOrEmpty(name))
		{
			return null;
		}

		lock (Lock)
		{
			if (Loaded.TryGetValue(name, out var assembly))
			{
				return assembly;
			}

			if (!Files.TryGetValue(name, out var path) || !Resolving.Add(name))
			{
				return null;
			}

			try
			{
				assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => !x.IsDynamic && string.Equals(x.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
				           ?? Assembly.LoadFrom(path);

				return Loaded[name] = assembly;
			}
			finally
			{
				Resolving.Remove(name);
			}
		}
	}
}
