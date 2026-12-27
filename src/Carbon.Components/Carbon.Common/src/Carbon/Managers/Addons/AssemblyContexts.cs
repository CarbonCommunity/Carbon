#if FERRITE
using System.Collections.Concurrent;
using System.Runtime.Loader;
using Ferrite.Mods;

namespace Carbon.Managers;

public static class AssemblyContexts
{
	private static readonly ConcurrentDictionary<string, Assembly> Shared = new(StringComparer.OrdinalIgnoreCase);
	private static readonly Dictionary<string, (byte[] Image, Assembly Assembly)> Libraries = new(StringComparer.OrdinalIgnoreCase);

	// Plugins compile against Image and run against Assembly: the same adapted bytes
	public static (byte[] Image, Assembly Assembly) LoadLibrary(string path)
	{
		var key = Path.GetFileNameWithoutExtension(path);
		lock (Libraries)
		{
			if (Libraries.TryGetValue(key, out var library))
			{
				return library;
			}

			var raw = File.ReadAllBytes(path);
			var image = Fix(path, raw);
			if (image == null)
			{
				return Libraries[key] = default;
			}

			var loaded = Find(AssemblyName.GetAssemblyName(path).Name);
			if (loaded != null && !ReferenceEquals(image, raw) && ReferencesUnity(loaded))
			{
				Logger.Warn($"'{Path.GetFileName(path)}' was loaded from '{loaded.Location}' as built for Unity before Carbon could adapt it: keep plugin libraries in '{Defines.GetLibFolder()}', not the server's bin");
			}

			var assembly = ReferenceEquals(image, raw) ? LoadShared(path) : LoadShared(image, path);
			return Libraries[key] = (image, assembly);
		}
	}

	public static bool ReferencesUnity(string path)
	{
		try
		{
			using var reader = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(path));
			var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(reader);
			return metadata.AssemblyReferences.Any(x => IsUnityName(metadata.GetString(metadata.GetAssemblyReference(x).Name)));
		}
		catch
		{
			return false;
		}
	}

	private static bool ReferencesUnity(Assembly assembly)
	{
		return assembly.GetReferencedAssemblies().Any(x => IsUnityName(x.Name));
	}

	private static bool IsUnityName(string name)
	{
		return name.StartsWith("UnityEngine", StringComparison.Ordinal) || name.StartsWith("Unity.", StringComparison.Ordinal);
	}

	public static byte[] Fix(string file, byte[] raw)
	{
		AssemblyFixResult fix;
		try
		{
			raw = UnnestFromModule(file, raw);
			fix = ModFix.FixAssembly(raw, new AssemblyFixOptions { References = { Defines.GetManagedFolder(), Defines.GetLibFolder(), Defines.GetPackagesFolder(), Defines.GetExtensionsFolder(), Defines.GetManagedModulesFolder() } });
		}
		catch (Exception ex)
		{
			Logger.Error($"Failed adapting '{file}' to Ferrite", ex);
			return raw;
		}

		var name = Path.GetFileName(file);
		if (fix.Refused)
		{
			Logger.Error($"Not loading {name}: it uses what this server hasn't got: {string.Join("; ", fix.Missing)}");
			return null;
		}

		if (fix.Changed)
		{
			Logger.Warn($"'{name}' was built for Unity and was adapted as it loaded ({string.Join(", ", fix.Fixed.Select(x => $"{x.Key} x{x.Value}"))}): ask its author for a Ferrite build.");
		}

		foreach (var warning in fix.Warnings)
		{
			Logger.Warn($"{name}: {warning}");
		}

		return fix.Assembly;
	}

	public static byte[] UnnestFromModule(string file, byte[] raw)
	{
		if (!HasModuleNestedTypes(raw))
		{
			return raw;
		}

		using var module = Mono.Cecil.ModuleDefinition.ReadModule(new MemoryStream(raw));
		var moduleType = module.GetType("<Module>");

		foreach (var nested in moduleType.NestedTypes.ToArray())
		{
			moduleType.NestedTypes.Remove(nested);

			var visibility = nested.IsNestedPublic ? Mono.Cecil.TypeAttributes.Public : Mono.Cecil.TypeAttributes.NotPublic;
			nested.Attributes = (nested.Attributes & ~Mono.Cecil.TypeAttributes.VisibilityMask) | visibility;

			while (module.Types.Any(x => x.Namespace == nested.Namespace && x.Name == nested.Name))
			{
				nested.Name += "_";
			}

			module.Types.Add(nested);
		}

		Logger.Debug($"'{Path.GetFileName(file)}' nests types in <Module>: moved them to the top level to load on Ferrite");

		using var output = new MemoryStream();
		module.Write(output);
		return output.ToArray();
	}

	private static bool HasModuleNestedTypes(byte[] raw)
	{
		try
		{
			using var reader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(raw));
			var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(reader);

			foreach (var handle in metadata.TypeDefinitions)
			{
				var declaring = metadata.GetTypeDefinition(handle).GetDeclaringType();
				if (!declaring.IsNil && System.Reflection.Metadata.Ecma335.MetadataTokens.GetRowNumber(declaring) == 1)
				{
					return true;
				}
			}
		}
		catch
		{
			// Not readable as metadata: ModFix reports it
		}

		return false;
	}

	public static Assembly LoadShared(string path)
	{
		var name = AssemblyName.GetAssemblyName(path).Name;
		return Find(name) ?? Shared.GetOrAdd(name, _ => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path)));
	}

	public static Assembly LoadShared(byte[] raw, string file)
	{
		string name;
		using (var reader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(raw)))
		{
			var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(reader);
			name = metadata.GetString(metadata.GetAssemblyDefinition().Name);
		}

		var existing = Find(name);
		if (existing != null)
		{
			Logger.Debug($"'{file}' is loaded already as {existing.GetName().Name} {existing.GetName().Version}: restart the server to load a changed copy");
			return existing;
		}

		return Shared.GetOrAdd(name, _ =>
		{
			using var stream = new MemoryStream(raw);
			return AssemblyLoadContext.Default.LoadFromStream(stream);
		});
	}

	/// <summary>Names of the extensions, modules, hooks and libraries Carbon loaded.</summary>
	public static IEnumerable<string> GetSharedNames()
	{
		return Shared.Keys;
	}

	public static Assembly LoadPlugin(byte[] raw, string pluginName)
	{
		var context = new PluginLoadContext(pluginName);
		using var stream = new MemoryStream(raw);
		return context.LoadFromStream(stream);
	}

	public static void UnloadIfUnused(Assembly assembly)
	{
		if (assembly == null || AssemblyLoadContext.GetLoadContext(assembly) is not PluginLoadContext { IsCollectible: true } context)
		{
			return;
		}

		if (Carbon.Assemblies.Plugins.Values.Any(x => x.CurrentAssembly == assembly))
		{
			return;
		}

		if (ModLoader.Packages.Any(package => package.Plugins != null && package.Plugins.Any(x => x.IsLoaded && x.GetType().Assembly == assembly)))
		{
			return;
		}

		try
		{
			context.Unload();
		}
		catch (InvalidOperationException)
		{
		}
	}

	private static Assembly Find(string name)
	{
		if (Shared.TryGetValue(name, out var assembly))
		{
			return assembly;
		}

		foreach (var loaded in AssemblyLoadContext.Default.Assemblies)
		{
			if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
			{
				return loaded;
			}
		}

		return null;
	}

	// Ferrite's method profiler can't time collectible assemblies. It's all plugins or none: a context that isn't
	// collectible can't resolve to an assembly in one that is ('// Requires:').
	public sealed class PluginLoadContext(string pluginName) : AssemblyLoadContext($"Carbon.Plugin.{pluginName}", !FerriteProfiler.IsLoaded)
	{
		protected override Assembly Load(AssemblyName assemblyName)
		{
			foreach (var plugin in Carbon.Assemblies.Plugins.Values)
			{
				if (Matches(plugin.CurrentAssembly, assemblyName))
				{
					return plugin.CurrentAssembly;
				}

				foreach (var history in plugin.History)
				{
					if (Matches(history.CurrentAssembly, assemblyName))
					{
						return history.CurrentAssembly;
					}
				}
			}

			return null;
		}

		private static bool Matches(Assembly assembly, AssemblyName name)
		{
			return assembly != null && string.Equals(assembly.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase);
		}
	}
}
#endif
