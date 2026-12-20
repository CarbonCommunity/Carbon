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
using Carbon.Profiler;
using Facepunch;
using Facepunch.Extend;
using Mono.Cecil;
using Steamworks.Data;
using UnityEngine;

namespace Carbon.Managers;

#pragma warning disable IDE0051

/// <summary>
/// Loads extensions (ICarbonExtension) from carbon/extensions, hot-reloading them on change.
/// </summary>
public class ExtensionManager : AddonManager
{
	private readonly string[] _directories =
	{
		Defines.GetExtensionsFolder(),
	};
	private static readonly string[] _references =
	{
		Defines.GetExtensionsFolder(),
		Defines.GetManagedFolder(),
		Defines.GetLibFolder(),
		Defines.GetRustManagedFolder(),
		Path.GetDirectoryName(typeof(object).Assembly.Location)
	};

	public static Dictionary<string, Assembly> ExtensionAssemblyCache = new();
	public static Resolver ResolverInstance;
	public static ReaderParameters ReadingParameters = new() { AssemblyResolver = ResolverInstance = new Resolver()};

	public class Resolver : IAssemblyResolver
	{
		internal Dictionary<string, AssemblyDefinition> Cache = new();

		public void Dispose()
		{
			Cache.Clear();
			Cache = null;
		}

		public AssemblyDefinition Resolve(AssemblyNameReference name)
		{
			if (Cache.TryGetValue(name.Name, out var assembly))
			{
				return assembly;
			}

#if FERRITE
			if (Defines.GetRustPatchedFile(name.Name) is { } patched)
			{
				Cache.Add(name.Name, assembly = AssemblyDefinition.ReadAssembly(patched, ReadingParameters));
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
						Cache.Add(name.Name, assembly = AssemblyDefinition.ReadAssembly(file, ReadingParameters));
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

	internal List<string> _created = [];
	internal List<string> _changed = [];
	internal List<string> _deleted = [];

	internal void Awake()
	{
		Services.FileWatcher.Watch(Watcher = new WatchFolder
		{
			Filter = "*.dll",
			IncludeSubFolders = false,
			Directory = Defines.GetExtensionsFolder(),

			OnEvent = e =>
			{
				if (!e.IsInitial) return;
				if (e.Type != WatcherChangeTypes.Created) return;

				if (!_created.Contains(e.Path) && !_changed.Contains(e.Path) && !_deleted.Contains(e.Path))
				{
					_created.Add(e.Path);
				}
			},
		});
	}

	internal void FixedUpdate()
	{
		foreach (var file in _created)
		{
			try
			{
				Load(file, "ExtensionManager.Created");
			}
			catch (Exception ex)
			{
				Logger.Error(ex);
			}
		}

		foreach (var file in _changed)
		{
			try
			{
				Unload(file, "ExtensionManager.Changed");
				Load(file, "ExtensionManager.Changed");
			}
			catch (Exception ex)
			{
				Logger.Error(ex);
			}
		}

		foreach (var file in _deleted)
		{
			try
			{
				Unload(file, "ExtensionManager.Deleted");
			}
			catch (Exception ex)
			{
				Logger.Error(ex);
			}
		}

		_created.Clear();
		_changed.Clear();
		_deleted.Clear();
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	public override Assembly Load(string file, string requester = null)
	{
		if (requester is null)
		{
			MethodBase caller = new StackFrame(1).GetMethod();
			requester = $"{caller.DeclaringType}.{caller.Name}";
		}

		var item = _loaded.FirstOrDefault(x => x.File == file);
		var definition = (AssemblyDefinition)null;
		var stream = (MemoryStream)null;
		var extension = (ICarbonExtension)null;
		var assemblyName = string.Empty;
		var result = (Assembly)null;

		if (File.Exists(file) && PathEx.HasExtension(file, ".dll"))
		{
			stream = new MemoryStream(File.ReadAllBytes(file));

			var assembly = AssemblyDefinition.ReadAssembly(stream, ReadingParameters);
			assemblyName = assembly.Name.Name;

			assembly.Name.Name = $"{assembly.Name.Name}_{Guid.NewGuid()}";

			foreach (var reference in assembly.MainModule.AssemblyReferences)
			{
				if (ResolverInstance.Cache.TryGetValue(reference.Name, out var assemblyDefinition))
				{
					reference.Name = assemblyDefinition.Name.Name;
				}
			}

			ResolverInstance.Cache[assemblyName] = assembly;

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
		result = _loader.Load(file, requester, _directories, AddonType.Extension)?.Assembly;

		if (result == null)
		{
			Logger.Error($"Failed loading extension '{file}': its assembly couldn't be loaded");

			Dispose();
			return null;
		}

		ExtensionAssemblyCache[result.FullName] = result;

		var isProfiled = MonoProfiler.TryStartProfileFor(MonoProfilerConfig.ProfileTypes.Extension, result, Path.GetFileNameWithoutExtension(file));
		Assemblies.Extensions.Update(Path.GetFileNameWithoutExtension(file), result, file, isProfiled);

		if (AssemblyManager.IsType<ICarbonExtension>(result, out var types))
		{
			var moduleFile = Path.Combine(Defines.GetExtensionsFolder(), $"{assemblyName}.dll");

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
					if (!typeof(ICarbonExtension).IsAssignableFrom(type))
					{
						continue;
					}

					extension = Activator.CreateInstance(type) as ICarbonExtension;


					moduleTypes.Add(type);
					item.Addon = extension;
				}
			}

			item.Types = moduleTypes;
		}

		if (extension == null)
		{
			Logger.Error($"Failed loading extension '{file}': it has no {nameof(ICarbonExtension)} entry point");

			Dispose();
			return null;
		}

		var arg = Pool.Get<CarbonEventArgs>();
		arg.Init(file);

		try
		{
			extension.Awake(arg);
			extension.OnLoaded(arg);

			Services.Events.Trigger(CarbonEvent.ExtensionLoaded, arg);

		}
		catch (Exception e)
		{
			Logger.Error($"Failed to instantiate module from type '{assemblyName}' [{file}]", e);

			Services.Events.Trigger(CarbonEvent.ExtensionLoadFailed, arg);
		}

		Pool.Free(ref arg);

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
		var arg = Pool.Get<CarbonEventArgs>();
		arg.Init(file);

		try
		{
			Services.Events.Trigger(CarbonEvent.ExtensionUnloaded, arg);

			item.Addon.OnUnloaded(EventArgs.Empty);
		}
		catch (Exception ex)
		{
			Logger.Error($"Failed unloading extension '{file}' (requested by {requester})", ex);

			Services.Events.Trigger(CarbonEvent.ExtensionUnloadFailed, arg);
		}

		Pool.Free(ref arg);

		_loaded.Remove(item);
	}
}
