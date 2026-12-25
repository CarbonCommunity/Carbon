using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using Carbon;
using Carbon.Startup.Core;
using Carbon.Startup.Extensions;
using Carbon.Publicizer;
using Doorstop.Utility;
using HarmonyLib;
using Logger = Doorstop.Utility.Logger;

namespace Startup;

[SuppressUnmanagedCodeSecurity]
public sealed class Entrypoint
{
	private static readonly string[] PreloadPostUpdate =
	[
		Path.Combine(Defines.GetLibFolder(), "0Harmony.dll"),
		Path.Combine(Defines.GetLibFolder(), "Ben.Demystifier.dll"),
		Path.Combine(Defines.GetLibFolder(), "ZstdSharp.dll"),
		Path.Combine(Defines.GetLibFolder(), "SharpCompress.dll"),
		Path.GetFullPath(Path.Combine(Defines.GetManagedFolder(), "Carbon.Compat.dll")),
		Path.GetFullPath(Path.Combine(Defines.GetLibFolder(), "protobuf-net.dll")),
		Path.GetFullPath(Path.Combine(Defines.GetLibFolder(), "protobuf-net.Core.dll")),
		Path.GetFullPath(Path.Combine(Defines.GetLibFolder(), "System.Collections.Immutable.dll")),
		Path.GetFullPath(Path.Combine(Defines.GetLibFolder(), "System.Reflection.Metadata.dll")),
		Path.GetFullPath(Path.Combine(Defines.GetLibFolder(), "Microsoft.CodeAnalysis.dll")),
		Path.GetFullPath(Path.Combine(Defines.GetLibFolder(), "Microsoft.CodeAnalysis.CSharp.dll")),
		Path.GetFullPath(Path.Combine(Defines.GetLibFolder(), "System.Diagnostics.DiagnosticSource.dll"))
	];
	private static readonly List<string> Delete =
	[
		Path.Combine(Defines.GetRustManagedFolder(), "x64"),
		Path.Combine(Defines.GetRustManagedFolder(), "x86"),
		Path.Combine(Defines.GetLibFolder(), "UniTask.dll"),
		Path.Combine(Defines.GetManagedFolder(), "Carbon.UniTask.dll"),
	];

	// Filled by package manifests (see PackageManifests)
	private static readonly Dictionary<(string directory, string filter), string> WildcardMove = new();
	private static readonly Dictionary<(string directory, string filter), string> WildcardCopy = new();
	private static readonly Dictionary<string, string> CopyTargetEmpty = new();
	private static readonly Dictionary<string, string> Move = new()
	{
		[Path.Combine(Defines.GetRootFolder(), "harmony")] = Path.Combine(Defines.GetRustRootFolder(), "HarmonyMods")
	};
	private static readonly Dictionary<string, string> Rename = new()
	{
		[Path.Combine(Defines.GetRootFolder(), "carbonauto.cfg")] = Path.Combine(Defines.GetRootFolder(), "config.auto.json"),
		[Path.Combine(Defines.GetRootFolder(), "config.auto.cfg")] = Path.Combine(Defines.GetRootFolder(), "config.auto.json")
	};

	#region Native MonoProfiler

	[DllImport("CarbonNative")]
	public static unsafe extern void init_profiler(char* ptr, int length);

	[DllImport("__Internal", CharSet = CharSet.Ansi)]
	public static extern void mono_dllmap_insert(ModuleHandle assembly, string dll, string func, string tdll, string tfunc);

	public static unsafe void InitNative()
	{
#if UNIX
        mono_dllmap_insert(ModuleHandle.EmptyHandle, "CarbonNative", null, Path.Combine(Defines.GetRootFolder(), "native", "libCarbonNative.so"), null);
#elif WIN
		mono_dllmap_insert(ModuleHandle.EmptyHandle, "CarbonNative", null, Path.Combine(Defines.GetRootFolder(), "native", "CarbonNative.dll"), null);
#endif

		var path = Path.Combine(Defines.GetRootFolder(), "config.profiler.json");

		fixed (char* ptr = path)
		{
			init_profiler(ptr, path.Length);
		}
	}

	#endregion

	public static void Start()
	{
		Config.Init(Defines.GetConfigFile());

		Logger.Log($" Initialized Carbon.Startup {typeof(Entrypoint).Assembly.GetName().Version}");

#if FERRITE
		var context = FerritePreload.Context;
		if (context == null)
		{
			Logger.Error(" No Ferrite preload context: Carbon starts from preload/Carbon.Ferrite.dll");
			Environment.ExitCode = 1;
			return;
		}

		ReadPackageManifests();
		PerformFileTasks();

		if (!FerritePreload.Register(context))
		{
			Environment.ExitCode = 1;
		}
		return;
#endif

		foreach (string file in PreloadPostUpdate)
		{
			try
			{
				Assembly assembly = Assembly.LoadFile(file);
				Logger.Log($" Preloaded {assembly.GetName().Name} {assembly.GetName().Version}");
			}
			catch (Exception e)
			{
				Logger.Log($"Unable to preload '{file}' ({e?.Message})");
			}
		}

		PreloadPackages();
		ReadPackageManifests();
		PerformPatch();
		PerformStartup();
	}

	/// <summary>
	/// Packages live outside Mono's search path, yet Rust types reference them through injected fields
	/// long before Carbon.Bootstrap attaches its resolver. Loading them up front lets Mono bind those references.
	/// </summary>
	public static void PreloadPackages()
	{
		if (!Directory.Exists(PackageManifests.Folder))
		{
			return;
		}

		foreach (var file in Directory.GetFiles(PackageManifests.Folder, "*.dll"))
		{
			try
			{
				var assembly = Assembly.LoadFile(Path.GetFullPath(file));
				Logger.Log($" Preloaded package {assembly.GetName().Name} {assembly.GetName().Version}");
			}
			catch (Exception e)
			{
				Logger.Log($"Unable to preload package '{file}' ({e?.Message})");
			}
		}
	}

	/// <summary>Merges the startup tasks and field injections declared by packages.</summary>
	public static void ReadPackageManifests()
	{
		PackageManifests.Read();

		foreach (var task in PackageManifests.Tasks)
		{
			switch (task.Action)
			{
				case StartupAction.Delete:
					Delete.Add(task.Path);
					break;
				case StartupAction.MoveMatching:
					WildcardMove[(task.Path, task.Filter)] = task.Target;
					break;
				case StartupAction.CopyIfEmpty:
					CopyTargetEmpty[task.Path] = task.Target;
					break;
				case StartupAction.CopyMatching:
					WildcardCopy[(task.Path, task.Filter)] = task.Target;
					break;
			}
		}

		Carbon.Publicizer.Patch.InjectedFields.AddRange(PackageManifests.Fields);
		PackageManifests.Fields.Clear();
	}

	public static void PerformPatch()
	{
		new Harmony("com.carbon.locationpatch").PatchCategory("location");
	}
	public static void PerformStartup()
	{
		try
		{
			InitNative();
		}
		catch (Exception ex)
		{
			Logger.Error("Failed to init native", ex);
		}

		var patchableFiles = Directory.EnumerateFiles(Defines.GetRustManagedFolder());

		Carbon.Publicizer.Patch.onBufferUpdate = arg =>
		{
			Carbon.PatchedAssemblies.AssemblyCache[Path.GetFileNameWithoutExtension(arg.path)] = arg.buffer;
		};
		Carbon.Publicizer.Patch.Init(Defines.GetModifierFolder(), Defines.GetManagedFolder(), Defines.GetRustManagedFolder());
		foreach (var file in patchableFiles)
		{
			try
			{
				var name = Path.GetFileName(file);
				var patch = BuiltInPatches.Current.FirstOrDefault(x => x.fileName.Equals(name));

				if (patch != null && patch.Execute())
				{
					patch.Load();
					if (Config.Singleton.DeveloperMode)
					{
						patch.Write(Path.Combine(Defines.GetDeveloperPatchedAssembliesFolder(), name));
					}
					continue;
				}

				if (!Config.Singleton.Publicizer.PublicizedAssemblies.Any(x => name.StartsWith(x, StringComparison.OrdinalIgnoreCase)))
				{
					continue;
				}

				patch = new Carbon.Publicizer.Patch(Path.GetDirectoryName(file), name);
				if (patch.Execute())
				{
					patch.Load();
					if (Config.Singleton.DeveloperMode)
					{
						patch.Write(Path.Combine(Defines.GetDeveloperPatchedAssembliesFolder(), name));
					}
				}
			}
			catch (Exception ex)
			{
				Logger.Error("Failed to patch", ex);
			}
		}
		Carbon.Publicizer.Patch.Uninit();

		PerformFileTasks();
	}

	public static void PerformFileTasks()
	{
		try
		{
			PerformMove();
			PerformWildcardMove();
			PerformRename();
			PerformCleanup();

			var fresh = !CopyTargetEmpty.Values.Any(x => Directory.Exists(x) && Directory.EnumerateFiles(x).Any());
			if (fresh)
			{
				PerformCopyTargetEmpty();
			}
			PerformWildcardCopy(fresh);
		}
		catch (Exception ex)
		{
			Logger.Error("Preloader fatal failure", ex);
		}
	}

#if FERRITE
	// On Ferrite, Carbon changes nothing outside carbon/ so the install stays vanilla
	private static bool MayChange(params string[] paths)
	{
		var root = Path.GetFullPath(Defines.GetRootFolder()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
		return paths.All(path => Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase));
	}
#else
	private static bool MayChange(params string[] paths)
	{
		return true;
	}
#endif
	public static void PerformCleanup()
	{
		foreach (var path in Delete)
		{
			if (!MayChange(path))
			{
				continue;
			}

			try
			{
				if (!File.Exists(path))
				{
					if (Directory.Exists(path))
					{
						Logger.Log($" Removed '{Path.GetFileName(path)}'");
						Directory.Delete(path, true);
					}

					continue;
				}

				Logger.Log($" Removed '{Path.GetFileName(path)}'");
				File.Delete(path);
			}
			catch (Exception ex)
			{
				Logger.Error($" Cleanup process error! Failed removing '{path}'", ex);
			}
		}
	}
	public static void PerformWildcardMove()
	{
		foreach (var fileWildcard in WildcardMove)
		{
			if (!MayChange(fileWildcard.Key.directory, fileWildcard.Value) || !Directory.Exists(fileWildcard.Key.directory))
			{
				continue;
			}

			var files = Directory.GetFiles(fileWildcard.Key.directory);

			foreach (var file in files)
			{
				if (!file.Contains(fileWildcard.Key.filter))
				{
					continue;
				}

				var destination = Path.Combine(fileWildcard.Value, Path.GetFileName(file));

				// Oxide prefers its extensions folder, so this copy would bring back an outdated duplicate
				if (File.Exists(destination) || WildcardCopy.Keys.Any(x => File.Exists(Path.Combine(x.directory, Path.GetFileName(file)))))
				{
					continue;
				}

				File.Move(file, destination);
				Logger.Log($" Moved {Path.GetFileName(file)} -> carbon/{Path.GetFileName(fileWildcard.Value)}");
			}
		}
	}
	public static void PerformCopyTargetEmpty()
	{
		if (!CopyTargetEmpty.Keys.Any(Directory.Exists))
		{
			return;
		}

		Logger.Log($" Fresh Carbon installation detected. Migrating existing directories.");

		foreach (var folder in CopyTargetEmpty)
		{
			if (!Directory.Exists(folder.Key))
			{
				continue;
			}

			if (!MayChange(folder.Value))
			{
				continue;
			}

			var target = new DirectoryInfo(folder.Value);

			if (target.GetFiles().Any())
			{
				continue;
			}

			try
			{
				Logger.Log($" Copied {folder.Key} -> carbon/{Path.GetFileName(folder.Value)}");
				OsEx.Copy(folder.Key, folder.Value);
			}
			catch (Exception e)
			{
				Logger.Debug($" Unable to copy '{folder.Key}' -> '{folder.Value}' ({e?.Message})");
			}
		}
	}
	public static void PerformWildcardCopy(bool fresh)
	{
		foreach (var fileWildcard in WildcardCopy)
		{
			if (!MayChange(fileWildcard.Value) || !Directory.Exists(fileWildcard.Key.directory))
			{
				continue;
			}

			foreach (var file in Directory.GetFiles(fileWildcard.Key.directory, fileWildcard.Key.filter))
			{
				var destination = Path.Combine(fileWildcard.Value, Path.GetFileName(file));

				// Carbon shuts the server down when Oxide's own DLLs load beside it
				if (File.Exists(destination) || Delete.Any(x => Path.GetFileName(x) == Path.GetFileName(file)))
				{
					continue;
				}

				if (!fresh)
				{
					Logger.Log($" Carbon does not load '{file}'. Copy it to '{fileWildcard.Value}' to use it.");
					continue;
				}

				try
				{
					File.Copy(file, destination);
					Logger.Log($" Copied {Path.GetFileName(file)} -> carbon/{Path.GetFileName(fileWildcard.Value)}");
				}
				catch (Exception ex)
				{
					Logger.Error($" Unable to copy '{file}' -> '{destination}'", ex);
				}
			}
		}
	}
	public static void PerformMove()
	{
		foreach (var folder in Move)
		{
			if (!MayChange(folder.Key, folder.Value) || !Directory.Exists(folder.Key))
			{
				continue;
			}

			if (!Directory.Exists(folder.Value))
			{
				Directory.CreateDirectory(folder.Value);
			}

			try
			{
				OsEx.Move(folder.Key, folder.Value);
			}
			catch (Exception e)
			{
				Logger.Debug($" Unable to move '{folder.Key}' -> '{folder.Value}' ({e?.Message})");
			}
		}
	}
	public static void PerformRename()
	{
		foreach (var file in Rename)
		{
			try
			{
				if (!File.Exists(file.Key) || !MayChange(file.Key, file.Value)) continue;

				File.Move(file.Key, file.Value);
			}
			catch (Exception e)
			{
				Logger.Debug($" Unable to rename '{file.Key}' -> '{file.Value}' ({e?.Message})");
			}
		}
	}
}
