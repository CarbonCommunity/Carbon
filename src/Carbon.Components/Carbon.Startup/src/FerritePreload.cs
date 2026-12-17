#if FERRITE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Carbon.Publicizer;
using Ferrite.Mods;
using Mono.Cecil;
using Logger = Doorstop.Utility.Logger;

namespace Carbon.Startup.Core;

// Hands Carbon's patches of Rust's assemblies to Ferrite's preloader (docs/FERRITE.md), as Doorstop's in-memory patching does on Unity
public static class FerritePreload
{
	public const string ContextKey = "Carbon.PreloadContext";

	public const int PatchVersion = 6;

	private const string LegacyMarkerKey = "Carbon.Install";

	private static string LegacyStateFolder => Path.Combine(Defines.GetRootFolder(), "ferrite");

	public static PreloadContext Context => AppDomain.CurrentDomain.GetData(ContextKey) as PreloadContext;

	public static bool Register(PreloadContext context)
	{
		var bin = Defines.GetRustManagedFolder();

		if (!RemoveLegacyInstall(bin))
		{
			return false;
		}

		var targets = GetTargets(bin);
		var dependents = GetDependents(bin, targets);

		foreach (var file in targets.Concat(dependents))
		{
			if (Patch.ReadAssemblyMetadata(Path.Combine(bin, file), LegacyMarkerKey) != null)
			{
				Logger.Error($" Rust's '{file}' was patched by an older Carbon and its original is gone. Verify the game files in Steam (or reinstall the server), then start again.");
				return false;
			}
		}

		Patch.InputDirectory = null;
		Patch.Init(Defines.GetModifierFolder(), Defines.GetManagedFolder(), bin);
		context.GameStarting += Patch.Uninit;
		context.GameStarting += FerriteBuildInfo.Apply;
		context.GameStarting += AddHarmonyModReferences;

		var cacheKey = ComputeCacheKey();

		foreach (var file in targets)
		{
			context.PatchAssembly(Path.GetFileNameWithoutExtension(file), assembly => PatchTarget(bin, file, assembly), cacheKey);
		}

		foreach (var file in dependents)
		{
			context.PatchAssembly(Path.GetFileNameWithoutExtension(file), assembly => Patch.RaiseOverrideAccess(assembly), cacheKey);
		}

		Logger.Log($" Registered {targets.Count + dependents.Count:n0} patches with Ferrite ({cacheKey[..12]}): {string.Join(", ", targets.Concat(dependents).Select(Path.GetFileNameWithoutExtension))}");
		return true;
	}

	/// <summary>
	/// Rust resolves the references of HarmonyMods beside its own Rust.Harmony.dll, which Carbon's patched copy is loaded away from.
	/// </summary>
	private static void AddHarmonyModReferences()
	{
		HarmonyLoader.AssemblyResolver.AddSearchDirectory(Defines.GetRustManagedFolder());
	}

	private static void PatchTarget(string bin, string file, AssemblyDefinition assembly)
	{
		var patch = BuiltInPatches.Current?.FirstOrDefault(x => x.fileName.Equals(file, StringComparison.OrdinalIgnoreCase)) ?? new Patch(bin, file);
		patch.assembly = assembly;

		if (!patch.Execute())
		{
			throw new Exception($"Carbon's patch of '{file}' didn't apply");
		}

		Logger.Log($" Patched '{file}'{(patch.modifiers != 0 || patch.members != 0 ? $" [{patch.modifiers:n0} mods, {patch.members:n0} flds]" : string.Empty)}");
	}

	// Undoes what older Carbons left: the in-place install (bin backups, the Harmony mod) and RustCarbonDedicated's patched folder
	private static bool RemoveLegacyInstall(string bin)
	{
		var root = Defines.GetRustRootFolder();
		TryDelete(Path.Combine(root, "HarmonyMods", "Carbon.Ferrite.dll"));
		TryDelete(Path.Combine(root, "RustCarbonDedicated.exe"));
		TryDelete(Path.Combine(root, "RustCarbonDedicated"));

		var originals = Path.Combine(LegacyStateFolder, "original");
		if (Directory.Exists(originals))
		{
			foreach (var original in Directory.GetFiles(originals, "*.dll"))
			{
				var file = Path.GetFileName(original);
				var installed = Path.Combine(bin, file);

				try
				{
					if (File.Exists(installed) && Patch.ReadAssemblyMetadata(installed, LegacyMarkerKey) == null)
					{
						// Already replaced by a Rust update or file check
						continue;
					}

					File.Copy(original, installed, true);
					Logger.Log($" Restored Rust's '{file}'");
				}
				catch (Exception ex)
				{
					Logger.Error($" Failed restoring Rust's '{file}' from '{originals}'", ex);
					return false;
				}
			}
		}

		try
		{
			if (Directory.Exists(LegacyStateFolder))
			{
				Directory.Delete(LegacyStateFolder, true);
				Logger.Log(" Removed carbon/ferrite: Ferrite keeps Carbon's patched assemblies now");
			}
		}
		catch (Exception ex)
		{
			Logger.Debug($" Failed removing carbon/ferrite ({ex.Message})");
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

	private static string ComputeCacheKey()
	{
		var managed = Defines.GetManagedFolder();
		var builder = new StringBuilder();
		builder.AppendLine($"patch:{PatchVersion}");
		builder.AppendLine($"publicized:{string.Join(",", Config.Singleton.Publicizer.PublicizedAssemblies.OrderBy(x => x, StringComparer.Ordinal))}");
		builder.AppendLine($"ignores:{string.Join(",", Config.Singleton.Publicizer.PublicizerMemberIgnores.Distinct().OrderBy(x => x, StringComparer.Ordinal))}");

		foreach (var file in new[] { "Carbon.Startup.dll", "Carbon.Bootstrap.dll" })
		{
			var path = Path.Combine(managed, file);
			builder.AppendLine($"carbon:{file}:{(File.Exists(path) ? Hash(path) : "none")}");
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

		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
	}

	private static string Hash(string file)
	{
		using var stream = File.OpenRead(file);
		return Convert.ToBase64String(SHA256.HashData(stream));
	}

	private static void TryDelete(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
				Logger.Log($" Removed '{path}' (left by an older Carbon)");
			}
		}
		catch (Exception ex)
		{
			Logger.Error($" Failed removing '{path}'", ex);
		}
	}
}
#endif
