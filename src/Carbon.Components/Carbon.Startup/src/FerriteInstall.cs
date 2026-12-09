#if FERRITE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Carbon.Publicizer;
using Mono.Cecil;
using Logger = Doorstop.Utility.Logger;

namespace Carbon.Startup.Core;

// Patches Rust's assemblies into carbon/ferrite/patched, which RustCarbonDedicated loads instead of bin (docs/FERRITE-LAUNCHER.md)
public static class FerriteInstall
{
	public const string MarkerKey = "Carbon.Install";

	public const int PatchVersion = 5;

	public static string StateFolder => Path.Combine(Defines.GetRootFolder(), "ferrite");
	public static string PatchedFolder => Path.Combine(StateFolder, "patched");

	// Backups from when Carbon patched bin in place
	private static string LegacyOriginalsFolder => Path.Combine(StateFolder, "original");
	private static string LegacyReplacedFolder => Path.Combine(StateFolder, "replaced");

	public static bool Prepare()
	{
		var bin = Defines.GetRustManagedFolder();

		if (!RestoreLegacyInstall(bin))
		{
			return false;
		}

		var targets = GetTargets(bin);
		var dependents = GetDependents(bin, targets);
		var files = targets.Concat(dependents).ToList();

		foreach (var file in files)
		{
			if (Patch.ReadAssemblyMetadata(Path.Combine(bin, file), MarkerKey) != null)
			{
				Logger.Error($" Rust's '{file}' was patched by an older Carbon and its original is gone. Verify the game files in Steam (or reinstall the server), then start again.");
				return false;
			}
		}

		var fingerprint = ComputeFingerprint(bin, files);

		Directory.CreateDirectory(PatchedFolder);
		RemoveUnwanted(files);

		var stale = files.Where(file => ReadMarker(Path.Combine(PatchedFolder, file)) != fingerprint).ToList();
		if (stale.Count == 0)
		{
			Logger.Log($" Rust's assemblies are patched for this Carbon ({fingerprint[..12]})");
			return true;
		}

		Logger.Log($" Patching Rust's assemblies into carbon/ferrite/patched: {string.Join(", ", stale)}");

		var failed = false;
		Patch.InputDirectory = null;
		Patch.Init(Defines.GetModifierFolder(), Defines.GetManagedFolder(), bin);
		try
		{
			foreach (var file in stale)
			{
				try
				{
					Patch patch;
					if (dependents.Contains(file))
					{
						patch = new Patch(bin, file);
						patch.assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(Path.Combine(bin, file))), patch.readerParameters);
						Patch.RaiseOverrideAccess(patch.assembly);
					}
					else
					{
						patch = BuiltInPatches.Current.FirstOrDefault(x => x.fileName.Equals(file)) ?? new Patch(bin, file);
						if (!patch.Execute())
						{
							throw new Exception("the patch didn't apply");
						}
					}

					patch.SetAssemblyMetadata(MarkerKey, fingerprint);
					patch.UpdateBuffer();
					Write(Path.Combine(PatchedFolder, file), patch.processed);
					patch.Dispose();
				}
				catch (Exception ex)
				{
					failed = true;
					Logger.Error($" Failed patching '{file}'", ex);

					TryDelete(Path.Combine(PatchedFolder, file));
				}
			}
		}
		finally
		{
			Patch.Uninit();
		}

		if (failed)
		{
			Logger.Error(" Carbon couldn't patch Rust's assemblies (see above).");
			return false;
		}

		Logger.Log(" Patched.");
		return true;
	}

	private static string ReadMarker(string file)
	{
		if (!File.Exists(file))
		{
			return null;
		}

		try
		{
			return Patch.ReadAssemblyMetadata(file, MarkerKey);
		}
		catch (Exception ex)
		{
			Logger.Debug($" Failed reading '{file}' ({ex.Message})");
			return null;
		}
	}

	// The launcher loads every assembly in the folder, so stale ones must go
	private static void RemoveUnwanted(List<string> files)
	{
		foreach (var path in Directory.GetFiles(PatchedFolder))
		{
			if (!files.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
			{
				Logger.Log($" Removed '{Path.GetFileName(path)}' from carbon/ferrite/patched");
				TryDelete(path);
			}
		}
	}

	// Undoes the old in-place install: restores bin from the backups and removes the Harmony mod
	private static bool RestoreLegacyInstall(string bin)
	{
		var harmonyMod = Path.Combine(Defines.GetRustRootFolder(), "HarmonyMods", "Carbon.Ferrite.dll");
		if (File.Exists(harmonyMod))
		{
			Logger.Log(" Removed HarmonyMods/Carbon.Ferrite.dll: RustCarbonDedicated starts Carbon now");
			TryDelete(harmonyMod);
		}

		if (!Directory.Exists(LegacyOriginalsFolder))
		{
			return true;
		}

		foreach (var original in Directory.GetFiles(LegacyOriginalsFolder, "*.dll"))
		{
			var file = Path.GetFileName(original);
			var installed = Path.Combine(bin, file);

			try
			{
				if (File.Exists(installed) && Patch.ReadAssemblyMetadata(installed, MarkerKey) == null)
				{
					// Already replaced by a Rust update or file check
					continue;
				}

				File.Copy(original, installed, true);
				Logger.Log($" Restored Rust's '{file}'");
			}
			catch (Exception ex)
			{
				Logger.Error($" Failed restoring Rust's '{file}' from '{LegacyOriginalsFolder}'", ex);
				return false;
			}
		}

		try
		{
			Directory.Delete(LegacyOriginalsFolder, true);
			if (Directory.Exists(LegacyReplacedFolder))
			{
				Directory.Delete(LegacyReplacedFolder, true);
			}
		}
		catch (Exception ex)
		{
			Logger.Debug($" Failed removing the old install's backups ({ex.Message})");
		}

		return true;
	}

	private static List<string> GetTargets(string bin)
	{
		return Directory.GetFiles(bin, "*.dll")
			.Select(Path.GetFileName)
			.Where(name => Config.Singleton.Publicizer.PublicizedAssemblies.Any(x => name.StartsWith(x, StringComparison.OrdinalIgnoreCase)))
			.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	// Assemblies overriding publicized members must be publicized too, or their types fail to load
	private static List<string> GetDependents(string bin, List<string> targets)
	{
		var targetNames = new HashSet<string>(targets.Select(Path.GetFileNameWithoutExtension), StringComparer.OrdinalIgnoreCase);
		var dependents = new List<string>();

		using var resolver = new DefaultAssemblyResolver();
		resolver.AddSearchDirectory(bin);
		resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));

		foreach (var path in Directory.GetFiles(bin, "*.dll").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
		{
			var file = Path.GetFileName(path);
			if (targets.Contains(file))
			{
				continue;
			}

			try
			{
				using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(path)), new ReaderParameters { AssemblyResolver = resolver });
				if (assembly.MainModule.AssemblyReferences.Any(x => targetNames.Contains(x.Name)) && Patch.RaiseOverrideAccess(assembly) > 0)
				{
					dependents.Add(file);
				}
			}
			catch (BadImageFormatException)
			{
			}
			catch (Exception ex)
			{
				Logger.Debug($" Skipped checking '{file}' ({ex.Message})");
			}
		}

		return dependents;
	}

	private static string ComputeFingerprint(string bin, List<string> files)
	{
		var builder = new StringBuilder();
		builder.AppendLine($"patch:{PatchVersion}");
		builder.AppendLine($"ignores:{string.Join(",", Config.Singleton.Publicizer.PublicizerMemberIgnores.Distinct().OrderBy(x => x, StringComparer.Ordinal))}");
		builder.AppendLine($"bootstrap:{File.Exists(Path.Combine(Defines.GetManagedFolder(), "Carbon.Bootstrap.dll"))}");

		foreach (var file in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
		{
			builder.AppendLine($"source:{file}:{Hash(Path.Combine(bin, file))}");
		}

		foreach (var (targetType, fieldName, fieldType) in Patch.InjectedFields.OrderBy(x => x.TargetType).ThenBy(x => x.FieldName))
		{
			builder.AppendLine($"field:{targetType}.{fieldName}:{fieldType.FullName}, {fieldType.Scope?.Name}");
		}

		var modifiers = Defines.GetModifierFolder();
		if (Directory.Exists(modifiers))
		{
			foreach (var file in Directory.GetFiles(modifiers).OrderBy(x => x, StringComparer.Ordinal))
			{
				builder.AppendLine($"modifier:{Path.GetFileName(file)}:{Hash(file)}");
			}
		}

		var inputs = builder.ToString();
		try
		{
			Directory.CreateDirectory(StateFolder);
			File.WriteAllText(Path.Combine(StateFolder, "fingerprint.txt"), inputs);
		}
		catch
		{
		}

		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(inputs))).ToLowerInvariant();
	}

	private static string Hash(string file)
	{
		using var stream = File.OpenRead(file);
		return Convert.ToBase64String(SHA256.HashData(stream));
	}

	private static void Write(string path, byte[] contents)
	{
		var temporary = path + ".tmp";
		File.WriteAllBytes(temporary, contents);
		File.Move(temporary, path, true);
	}

	private static void TryDelete(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch (Exception ex)
		{
			Logger.Error($" Failed removing '{path}'", ex);
		}
	}
}
#endif
