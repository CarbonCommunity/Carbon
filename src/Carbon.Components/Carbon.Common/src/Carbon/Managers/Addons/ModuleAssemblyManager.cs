using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Carbon.Events;
using Carbon.Components;
using Carbon.Extensions;
using Carbon.Pooling;
using Carbon.Profiler;
using Facepunch;
using Facepunch.Extend;
using Mono.Cecil;

namespace Carbon.Managers;
#pragma warning disable IDE0051

/// <summary>
/// Loads module assemblies (IModulePackage) from carbon/managed/modules, hot-reloading them on change.
/// </summary>
public class ModuleAssemblyManager : AddonManager
{
	private static readonly string[] _references =
	{
		Defines.GetManagedModulesFolder(),
		Defines.GetExtensionsFolder(),
		Defines.GetManagedFolder(),
		Defines.GetLibFolder(),
		Defines.GetRustManagedFolder(),
		Path.GetDirectoryName(typeof(object).Assembly.Location)
	};

	public static Dictionary<string, Assembly> ModuleAssemblyCache = new();
	private static readonly HashSet<string> _names = new();
	private static readonly Dictionary<string, string> _renamed = new();

	/// <summary>Lives for one load, because what it reads takes more memory than the modules themselves.</summary>
	private class Resolver : IAssemblyResolver
	{
		private readonly Dictionary<string, AssemblyDefinition> _cache = new();
		private readonly ReaderParameters _parameters;

		public Resolver() => _parameters = new ReaderParameters { AssemblyResolver = this };

		public void Dispose() => _cache.Clear();

		public AssemblyDefinition Resolve(AssemblyNameReference name)
		{
			if (_cache.TryGetValue(name.Name, out var assembly))
			{
				return assembly;
			}

#if FERRITE
			if (Defines.GetRustPatchedFile(name.Name) is { } patched)
			{
				_cache.Add(name.Name, assembly = AssemblyDefinition.ReadAssembly(patched, _parameters));
				return assembly;
			}
#endif

			var found = false;
			foreach(var directory in _references)
			{
				foreach(var file in Directory.GetFiles(directory))
				{
					if (PathEx.HasExtension(file, ".dll") &&
						Path.GetFileNameWithoutExtension(file) == name.Name)
					{
						_cache.Add(name.Name, assembly = AssemblyDefinition.ReadAssembly(file, _parameters));
						found = true;
					}

					if (found) break;
				}

				if (found) break;
			}

			return assembly;
		}

		public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
		{
			return Resolve(name);
		}
	}

	internal void Awake()
	{
		Services.FileWatcher.Watch(Watcher = new WatchFolder
		{
			Filter = "*.dll",
			IncludeSubFolders = false,
			Directory = Defines.GetManagedModulesFolder(),

			OnEvent = e =>
			{
				if (!e.IsInitial) return;
				if (e.Type != WatcherChangeTypes.Created) return;

				Load(e.Path, "ModuleManager.Created");
			},
		});
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public override Assembly Load(string file, string requester = null)
	{
		var item = _loaded.FirstOrDefault(x => x.File == file);
		var definition = (AssemblyDefinition)null;
		var stream = (MemoryStream)null;
		var module = (IModulePackage)null;
		var assemblyName = string.Empty;
		var result = (Assembly)null;

		if (File.Exists(file) && PathEx.HasExtension(file, ".dll"))
		{
			var raw = File.ReadAllBytes(file);
			stream = new MemoryStream(raw);

			var assembly = AssemblyDefinition.ReadAssembly(stream, new ReaderParameters { AssemblyResolver = new Resolver() });
			assemblyName = assembly.Name.Name;

			// Named after its content, so plugins compiled against it stay good after a restart. Loading it again needs another name.
			var name = $"{assemblyName}_{Util.md5(raw)}";
			assembly.Name.Name = _names.Add(name) ? name : $"{assemblyName}_{Guid.NewGuid()}";

			foreach (var reference in assembly.MainModule.AssemblyReferences)
			{
				if (_renamed.TryGetValue(reference.Name, out var renamed))
				{
					reference.Name = renamed;
				}
			}

			_renamed[assemblyName] = assembly.Name.Name;

			definition = assembly;
		}

		if (definition == null || string.IsNullOrEmpty(assemblyName))
		{
			Dispose();
			return null;
		}

		using MemoryStream memoryStream = new MemoryStream();
		definition.Write(memoryStream);
		memoryStream.Position = 0;
		definition.Dispose();

		var bytes = memoryStream.ToArray();

		if (!AssemblyManager.Convert(file, AddonType.Module, ref bytes))
		{
			Dispose();
			return null;
		}

#if FERRITE
		bytes = AssemblyContexts.Fix(file, bytes);
		if (bytes == null)
		{
			Dispose();
			return null;
		}

		bytes = MonoProfiler.Instrument(MonoProfilerConfig.ProfileTypes.Module, Path.GetFileNameWithoutExtension(file), bytes);
		result = AssemblyContexts.LoadShared(bytes, file);
#else
		result = Assembly.Load(bytes);
#endif
		ModuleAssemblyCache[result.FullName] = result;

		var isProfiled = MonoProfiler.TryStartProfileFor(MonoProfilerConfig.ProfileTypes.Module, result, Path.GetFileNameWithoutExtension(file));
		Assemblies.Modules.Update(Path.GetFileNameWithoutExtension(file), result, file, isProfiled);

		if (AssemblyManager.IsType<IModulePackage>(result, out var types))
		{
			var moduleFile = Path.Combine(Defines.GetManagedModulesFolder(), $"{assemblyName}.dll");

			if (item == null)
			{
				_loaded.Add(item = new() { File = moduleFile });
			}

			item.PostProcessedRaw = bytes;
			item.Shared = result.GetTypes();

			var moduleTypes = new List<Type>();

			if (types != null)
			{
				foreach (var type in types)
				{
					if (!typeof(IModulePackage).IsAssignableFrom(type)) continue;

					module = Activator.CreateInstance(type) as IModulePackage;

					moduleTypes.Add(type);
					item.Addon = module;
				}
			}

			item.Types = moduleTypes;
		}

		if (module == null)
		{
			Logger.Error($"Failed loading module '{file}'");

			Dispose();
			return null;
		}

		try
		{
			var arg = Pool.Get<CarbonEventArgs>();
			arg.Init(file);

			module.Awake(arg);
			module.OnLoaded(arg);

			Pool.Free(ref arg);

			var arg2 = Pool.Get<ModuleEventArgs>();
			arg2.Init(file, module, item.Shared);
			Services.Events.Trigger(CarbonEvent.ModuleLoaded, arg2);
			Pool.Free(ref arg2);
		}
		catch (Exception e)
		{
			Logger.Error($"Failed to instantiate module from type '{assemblyName}' [{file}]", e);

			var arg2 = Pool.Get<ModuleEventArgs>();
			arg2.Init(file, module, item.Shared);
			Services.Events.Trigger(CarbonEvent.ModuleLoadFailed, arg2);
			Pool.Free(ref arg2);
		}

		Dispose();

		void Dispose()
		{
			stream?.Dispose();
		}

		return result;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public override void Unload(string file, string requester)
	{
		var item = _loaded.FirstOrDefault(x => x.File == file);

		if (item == null)
		{
			Logger.Log($"Couldn't find module '{file}' (requested by {requester})");
			return;
		}

		try
		{
			var arg = Pool.Get<ModuleEventArgs>();
			arg.Init(file, (IModulePackage)item.Addon, null);
			Services.Events.Trigger(CarbonEvent.ModuleUnloaded, arg);
			Pool.Free(ref arg);

			item.Addon.OnUnloaded(EventArgs.Empty);
		}
		catch (Exception ex)
		{
			Logger.Error($"Failed unloading module '{file}' (requested by {requester})", ex);

			var arg = Pool.Get<ModuleEventArgs>();
			arg.Init(file, (IModulePackage)item.Addon, null);
			Services.Events.Trigger(CarbonEvent.ModuleUnloadFailed, arg);
			Pool.Free(ref arg);
		}

		_loaded.Remove(item);
	}
}
