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

// Ferrite can't replace a loaded assembly, so what Startup patches in memory under Doorstop is written to Rust's files
public static class FerriteInstall
{
	public const string MarkerKey = "Carbon.Install";

	public const int PatchVersion = 3;

	public static string StateFolder => Path.Combine(Defines.GetRootFolder(), "ferrite");
	public static string OriginalsFolder => Path.Combine(StateFolder, "original");
	public static string ReplacedFolder => Path.Combine(StateFolder, "replaced");

	public static bool EnsureInstalled()
	{
		var bin = Defines.GetRustManagedFolder();
		var targets = GetTargets(bin);
		var dependents = GetDependents(bin, targets);
		var fingerprint = ComputeFingerprint(bin, targets.Concat(dependents).ToList());

		var stale = new List<string>();
		foreach (var file in targets.Concat(dependents))
		{
			string marker = null;
			try
			{
				marker = Patch.ReadAssemblyMetadata(Path.Combine(bin, file), MarkerKey);
			}
			catch (Exception ex)
			{
				Logger.Error($" Failed reading '{file}'", ex);
			}

			if (marker == fingerprint)
			{
				continue;
			}

			if (marker == null)
			{
				Directory.CreateDirectory(OriginalsFolder);
				File.Copy(Path.Combine(bin, file), Path.Combine(OriginalsFolder, file), true);
			}
			else if (!File.Exists(Path.Combine(OriginalsFolder, file)))
			{
				Logger.Error($" '{file}' was patched by another Carbon install and Rust's copy of it is gone. Verify the game files in Steam (or reinstall the server), then restart.");
				return false;
			}

			stale.Add(file);
		}

		if (stale.Count == 0)
		{
			Logger.Log($" Rust's assemblies are installed for this Carbon ({fingerprint[..12]})");
			return true;
		}

		Logger.Log($" Installing Carbon into Rust's assemblies on disk: {string.Join(", ", stale)}");

		var failed = false;
		Patch.InputDirectory = OriginalsFolder;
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
						patch.assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(Path.Combine(OriginalsFolder, file))), patch.readerParameters);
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
					Replace(Path.Combine(bin, file), patch.processed);
					patch.Dispose();
				}
				catch (Exception ex)
				{
					failed = true;
					Logger.Error($" Failed installing into '{file}'", ex);
				}
			}
		}
		finally
		{
			Patch.InputDirectory = null;
			Patch.Uninit();
		}

		if (failed)
		{
			Logger.Error(" Carbon couldn't be installed into Rust's assemblies (see above).");
		}
		else
		{
			Logger.Log(" Installed. Restart the server: it is running on the files as they were.");
		}

		return false;
	}

	private static List<string> GetTargets(string bin)
	{
		return Directory.GetFiles(bin, "*.dll")
			.Select(Path.GetFileName)
			.Where(name => Config.Singleton.Publicizer.PublicizedAssemblies.Any(x => name.StartsWith(x, StringComparison.OrdinalIgnoreCase)))
			.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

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
				var source = Patch.ReadAssemblyMetadata(path, MarkerKey) != null && File.Exists(Path.Combine(OriginalsFolder, file)) ? Path.Combine(OriginalsFolder, file) : path;

				using var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(source)), new ReaderParameters { AssemblyResolver = resolver });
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

	private static string ComputeFingerprint(string bin, List<string> targets)
	{
		var builder = new StringBuilder();
		builder.AppendLine($"patch:{PatchVersion}");
		builder.AppendLine($"targets:{string.Join(",", targets)}");
		builder.AppendLine($"ignores:{string.Join(",", Config.Singleton.Publicizer.PublicizerMemberIgnores.Distinct().OrderBy(x => x, StringComparer.Ordinal))}");
		builder.AppendLine($"bootstrap:{File.Exists(Path.Combine(Defines.GetManagedFolder(), "Carbon.Bootstrap.dll"))}");

		foreach (var (targetType, fieldName, fieldType) in Patch.InjectedFields.OrderBy(x => x.TargetType).ThenBy(x => x.FieldName))
		{
			builder.AppendLine($"field:{targetType}.{fieldName}:{fieldType.FullName}, {fieldType.Scope?.Name}");
		}

		var modifiers = Defines.GetModifierFolder();
		if (Directory.Exists(modifiers))
		{
			foreach (var file in Directory.GetFiles(modifiers).OrderBy(x => x, StringComparer.Ordinal))
			{
				builder.AppendLine($"modifier:{Path.GetFileName(file)}:{Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(file)))}");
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

	private static void Replace(string path, byte[] contents)
	{
		var temporary = path + ".carbon";
		File.WriteAllBytes(temporary, contents);

		Directory.CreateDirectory(ReplacedFolder);
		var replaced = Path.Combine(ReplacedFolder, $"{Path.GetFileName(path)}.{DateTime.UtcNow:yyyyMMddHHmmss}");

		File.Move(path, replaced);
		try
		{
			File.Move(temporary, path);
		}
		catch
		{
			File.Move(replaced, path);
			throw;
		}

		foreach (var old in Directory.GetFiles(ReplacedFolder, Path.GetFileName(path) + ".*").Where(x => x != replaced))
		{
			try
			{
				File.Delete(old);
			}
			catch
			{
			}
		}
	}
}
#endif
