using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Carbon.Core;
using Carbon.Extensions;
using Mono.Cecil;
using Newtonsoft.Json;

namespace Doorstop.Utility;

public static class SelfUpdater
{
	private const string Repository = "CarbonCommunity/Carbon";
	private const string CarbonVersionsEndpoint = "https://api.carbonmod.gg/releases";

	private const int ConnectTimeout = 10;
	private const int VersionsMaxTime = 20;
	private const int GithubVersionMaxTime = 10;
	private const int PatchMaxTime = 300;

	private static string CurlTimeouts(int maxTime) => $"--connect-timeout {ConnectTimeout} --max-time {maxTime}";

	private static OsType Platform;
	private static ReleaseType Release;
	private static string Target;
	private static string Flavor;
	private static bool IsMinimal;
	private static string BuildTag;
	private static Version LocalCarbonProtocol;
	private static Version LocalRustProtocol;
	/// <summary>Ferrite builds are published in their own releases, next to the Unity ones.</summary>
	private const string TagSuffix =
#if FERRITE
		"_ferrite";
#else
		"";
#endif
	private static readonly string[] Files =
	[
		"carbon/managed",
		"carbon/native",
#if FERRITE
		PreloadFile
#endif
	];
#if FERRITE
	private const string PreloadFile = "preload/Carbon.Ferrite.dll";
#endif
	private const string PendingSuffix = ".update-new";
	private const string ReplacedSuffix = ".update-old";
	// Release tag the build was published under, falls back to the channel's default tag (i.e. local builds)
	private static string Tag => BuildTag ?? DefaultTag;
	private static string DefaultTag => Release switch
	{
		ReleaseType.Edge => $"edge{TagSuffix}_build",
		ReleaseType.Experimental => $"experimental{TagSuffix}_build",
		ReleaseType.RustRelease => $"rustbeta_release{TagSuffix}_build",
		ReleaseType.RustStaging => $"rustbeta_staging{TagSuffix}_build",
		ReleaseType.RustAux01 => $"rustbeta_aux01{TagSuffix}_build",
		ReleaseType.RustAux02 => $"rustbeta_aux02{TagSuffix}_build",
		ReleaseType.RustAux03 => $"rustbeta_aux03{TagSuffix}_build",
		ReleaseType.RustAux04 => $"rustbeta_aux04{TagSuffix}_build",
		ReleaseType.Production => $"production{TagSuffix}_build",
		_ => throw new ArgumentOutOfRangeException()
	};
	private static string File => Platform switch
	{
		OsType.Windows => $"Carbon.Windows.{Target}{Flavor}.zip",
		OsType.Linux => $"Carbon.Linux.{Target}{Flavor}.tar.gz",
		_ => throw new ArgumentOutOfRangeException()
	};
	private static string LocalProtocolFile => Path.Combine(Defines.GetRootFolder(), ".protocol");

	private enum OsType { Windows, Linux }
	private enum ReleaseType { Edge, Experimental, RustRelease, RustStaging, RustAux01, RustAux02, RustAux03, RustAux04, Production }

	internal static void Init()
	{
		CleanupReplacedFiles();

		Platform = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) switch
		{
			true => OsType.Windows,
			false => OsType.Linux
		};

		Release =
#if PROD
		ReleaseType.Production;
#elif EXPERIMENTAL
		ReleaseType.Experimental;
#elif RUST_STAGING
		ReleaseType.RustStaging;
#elif RUST_RELEASE
		ReleaseType.RustRelease;
#elif RUST_AUX01
		ReleaseType.RustAux01;
#elif RUST_AUX02
		ReleaseType.RustAux02;
#elif RUST_AUX03
		ReleaseType.RustAux03;
#elif RUST_AUX04
		ReleaseType.RustAux04;
#else
		ReleaseType.Edge;
#endif

		IsMinimal =
#if MINIMAL
			true;
#else
			false;
#endif

		Target = IsMinimal ? "Minimal" :
#if DEBUG
		"Debug";
#else
		"Release";
#endif

		// Stay on the same flavor when self-updating
		Flavor =
#if FERRITE
			".Ferrite" +
#endif
#if VANILLA
			".Vanilla";
#else
			string.Empty;
#endif

		BuildTag = typeof(SelfUpdater).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false)
			.Cast<AssemblyMetadataAttribute>()
			.FirstOrDefault(x => x.Key == "CarbonTag" && !string.IsNullOrEmpty(x.Value))?.Value;

		if (System.IO.File.Exists(LocalProtocolFile))
		{
			var lines = System.IO.File.ReadAllLines(LocalProtocolFile);
			if (lines.Length >= 1 && Version.TryParse(lines[0], out var rustProtocol))
			{
				LocalRustProtocol = rustProtocol;
			}
			if (lines.Length >= 2 && Version.TryParse(lines[1], out var carbonProtocol))
			{
				LocalCarbonProtocol = carbonProtocol;
			}
		}
	}

	internal static void Execute()
	{
		var versionOverride = GetVersionOverride();
		var hasVersionOverride = !string.IsNullOrEmpty(versionOverride);
		var version = hasVersionOverride ? null : GetPublishedVersion();

		if (!hasVersionOverride && version == null)
		{
			Logger.Log($" No published Carbon version found for tag '{Tag}', skipping self-update.");
			return;
		}

		if (!hasVersionOverride && version.Version.Equals(Versions.CurrentVersion))
		{
			Logger.Log($" Carbon {Target} is up to date, no self-updating necessary. Running {Release} build [{Versions.CurrentVersion}] on tag '{Tag}'.");
			return;
		}

#if PROD
		var currentRustProtocol = string.Empty;
		if (!hasVersionOverride && !HasValidLocalProtocol(version, out currentRustProtocol))
		{
			Logger.Log($" Skipped self-updating since the pending Carbon update has changed its protocol. Update the Rust server to self-update!");
			return;
		}
#endif

		var url = versionOverride ?? GithubReleaseUrl(File);

		if (hasVersionOverride)
		{
			Logger.Log($" Carbon version override detected and now self-updating - {Release} [{Tag}] on {Platform} [{url}]");
		}
		else
		{
			Logger.Log($" Carbon {Target} is out of date and now self-updating - {Release} [{Tag}] on {Platform} [{Versions.CurrentVersion} -> {version.Version}]");
		}

		if (!OsEx.ExecuteProcess("curl", $"-s {CurlTimeouts(PatchMaxTime)} -H \"Cache-Control: no-store, no-cache, must-revalidate, max-age=0\" -H \"Pragma: no-cache\" -fSL -o \"{Path.Combine(Defines.GetTempFolder(), "patch.zip")}\" \"{url}\""))
		{
			Logger.Error($"Failed downloading Carbon update from '{url}', skipping self-update.", null);
			return;
		}

#if PROD
		if (!hasVersionOverride)
		{
			WriteLocalProtocol(currentRustProtocol, version.Protocol);
		}
#endif

		var count = 0;

		try
		{
			var patchPath = Path.Combine(Defines.GetTempFolder(), "patch.zip");

			Console.Write(" Updating Carbon... ");

#if UNIX
			var archive = new TarGzReader(patchPath);
			foreach (var entry in archive.Entries)
			{
				if (string.IsNullOrEmpty(entry.Name) || !Files.Any(x => entry.Name.Contains(x)))
				{
					continue;
				}

				if (UpdateFile(entry.Name, entry.Size, entry.Open))
				{
					count++;
				}
			}
#else
			using var archive = ZipFile.OpenRead(patchPath);
			foreach (var entry in archive.Entries)
			{
				if (string.IsNullOrEmpty(entry.Name) || !Files.Any(x => entry.FullName.Contains(x)))
				{
					continue;
				}

				if (UpdateFile(entry.FullName, entry.Length, entry.Open))
				{
					count++;
				}
			}
#endif

			Console.WriteLine(string.Empty);
		}
		catch (Exception e)
		{
			Logger.Error($"Error while updating 'Carbon [{Platform}]'", e);
		}

		if (hasVersionOverride)
		{
			Logger.Log($" Carbon finished self-updating the custom version override with {count:n0} files. You're now running the latest build.");
		}
		else
		{
			Logger.Log($" Carbon {Target} finished self-updating {count:n0} files. You're now running the latest {Release} build.");
		}
	}

	private static bool UpdateFile(string entryName, long size, Func<Stream> open)
	{
		var relativeFilePath = entryName.Replace("carbon/", string.Empty).Replace("carbon\\", string.Empty);
		var root = Defines.GetRootFolder();
#if FERRITE
		if (entryName.Contains(PreloadFile))
		{
			relativeFilePath = PreloadFile;
			root = Defines.GetRustRootFolder();
		}
#endif

		try
		{
			using var stream = open();
			ReplaceFile(Path.Combine(root, relativeFilePath), stream);
			Console.Write($"{Environment.NewLine} - {relativeFilePath} ({size.Format().ToUpper()})");
			return true;
		}
		catch (Exception ex)
		{
			Console.Write($"{Environment.NewLine} Failed updating '{relativeFilePath}', skipping ({ex.Message})");
			return false;
		}
	}

	/// <summary>Swaps the file out instead of writing into it, since assemblies that are in use can be renamed but not overwritten.</summary>
	internal static void ReplaceFile(string destination, Stream content)
	{
		var pending = destination + PendingSuffix;
		var replaced = destination + ReplacedSuffix;

		Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

		using (var fileStream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
		{
			content.CopyTo(fileStream);
		}

		if (!System.IO.File.Exists(destination))
		{
			System.IO.File.Move(pending, destination);
			return;
		}

		System.IO.File.Delete(replaced);
		System.IO.File.Move(destination, replaced);

		try
		{
			System.IO.File.Move(pending, destination);
		}
		catch
		{
			System.IO.File.Move(replaced, destination);
			throw;
		}

		TryDelete(replaced);
	}

	/// <summary>Removes what the previous update had to leave behind because it was in use.</summary>
	private static void CleanupReplacedFiles()
	{
		string[] folders =
		[
			Path.Combine(Defines.GetRootFolder(), "managed"),
			Path.Combine(Defines.GetRootFolder(), "native"),
#if FERRITE
			Path.Combine(Defines.GetRustRootFolder(), "preload")
#endif
		];

		foreach (var folder in folders.Where(Directory.Exists))
		{
			foreach (var file in Directory.GetFiles(folder, "*.update-*", SearchOption.AllDirectories))
			{
				if (file.EndsWith(PendingSuffix) || file.EndsWith(ReplacedSuffix))
				{
					TryDelete(file);
				}
			}
		}
	}

	private static void TryDelete(string file)
	{
		try
		{
			System.IO.File.Delete(file);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
		}
	}

	internal static bool HasValidLocalProtocol(Versions.VersionValue version, out string currentRustProtocol)
	{
		using var rustGlobal = new MemoryStream(System.IO.File.ReadAllBytes(Path.Combine(Defines.GetRustManagedFolder(), "Rust.Global.dll")));
		var rustGlobalAssembly = AssemblyDefinition.ReadAssembly(rustGlobal);
		var protocol = rustGlobalAssembly.MainModule.GetType("Rust.Protocol");
		var networkProtocol = protocol.Fields.FirstOrDefault(x => x.Name == "network").Constant;
		var saveProtocol = protocol.Fields.FirstOrDefault(x => x.Name == "save").Constant;
		var reportProtocol = protocol.Fields.FirstOrDefault(x => x.Name == "report").Constant;
		currentRustProtocol = $"{networkProtocol}.{saveProtocol}.{reportProtocol}";
		var rustProtocol = Version.Parse(currentRustProtocol);
		rustGlobalAssembly.Dispose();
		rustGlobalAssembly = null;

		// Installs that never self-updated have no .protocol, they start from this build's protocol on the current Rust
		if ((LocalCarbonProtocol == null || LocalRustProtocol == null) && GetBuildProtocol() is { } buildProtocol)
		{
			LocalRustProtocol = rustProtocol;
			LocalCarbonProtocol = buildProtocol;
			WriteLocalProtocol(currentRustProtocol, buildProtocol.ToString());
		}
		if (LocalCarbonProtocol == null || LocalRustProtocol == null)
		{
			return true;
		}
		if (!Version.TryParse(version.Protocol, out var carbonUpdateProtocol))
		{
			return true;
		}
		// If the Carbon update has a higher revision, assume it's a mandatory Carbon update regardless of protocol
		if (LocalCarbonProtocol.Revision < carbonUpdateProtocol.Revision)
		{
			return true;
		}

		// Rust protocol changed - meaning Rust has updated its protocol since the last boot time
		if (LocalRustProtocol != rustProtocol)
		{
			return true;
		}

		// Carbon protocol is the same, allow the update to go through
		if (LocalCarbonProtocol == carbonUpdateProtocol)
		{
			return true;
		}

		// Don't update Carbon if the pending Carbon update protocol changed and the Rust server hasn't updated yet
		return false;
	}

	/// <summary>Carbon protocol this build was made for, stored as its file version.</summary>
	internal static Version GetBuildProtocol()
	{
		var fileVersion = typeof(SelfUpdater).Assembly.GetCustomAttributes(typeof(AssemblyFileVersionAttribute), false)
			.Cast<AssemblyFileVersionAttribute>()
			.FirstOrDefault()?.Version;

		return Version.TryParse(fileVersion, out var protocol) ? protocol : null;
	}

	internal static void WriteLocalProtocol(string rustProtocol, string carbonProtocol)
	{
		System.IO.File.WriteAllText(LocalProtocolFile, $"{rustProtocol}\n{carbonProtocol}");
	}

	internal static bool GetCarbonVersions()
	{
		var tempPath = Path.Combine(Defines.GetTempFolder(), "versions.json");
		var gotVersions = OsEx.ExecuteProcess("curl", $"-s {CurlTimeouts(VersionsMaxTime)} -H \"Cache-Control: no-store, no-cache, must-revalidate, max-age=0\" -H \"Pragma: no-cache\" -fSL -o \"{tempPath}\" \"{CarbonVersionsEndpoint}\"");

		if (!gotVersions)
		{
			Logger.Log($" Unable to fetch Carbon versions from '{CarbonVersionsEndpoint}'.");
			return false;
		}

		return Versions.Init(System.IO.File.ReadAllText(tempPath));
	}

	/// <summary>Latest version of this build's tag, from GitHub's release when Carbon's API is unreachable or doesn't list it.</summary>
	internal static Versions.VersionValue GetPublishedVersion()
	{
		var version = Versions.GetVersion(Tag);

		return string.IsNullOrEmpty(version?.Version) ? GetGithubVersion() : version;
	}

	internal static Versions.VersionValue GetGithubVersion()
	{
		var tempPath = Path.Combine(Defines.GetTempFolder(), "version.info");
		var url = GithubReleaseUrl($"Carbon.{Platform}.{Target}.info");

		Logger.Log($" Carbon's API has no version for tag '{Tag}', checking GitHub..");

		if (!OsEx.ExecuteProcess("curl", $"-s {CurlTimeouts(GithubVersionMaxTime)} -fSL -o \"{tempPath}\" \"{url}\""))
		{
			return null;
		}

		try
		{
			var version = JsonConvert.DeserializeObject<Versions.VersionValue>(System.IO.File.ReadAllText(tempPath));
			return string.IsNullOrEmpty(version?.Version) ? null : version;
		}
		catch (Exception ex)
		{
			Logger.Error($" Failed reading the Carbon version from '{url}'", ex);
			return null;
		}
	}

	internal static string GithubReleaseUrl(string file)
	{
		return $"https://github.com/{Repository}/releases/download/{Tag}/{file}";
	}

	internal static string GetVersionOverride()
	{
		var path = Path.Combine(Defines.GetTempFolder(), "versionoverride.txt");
		if (System.IO.File.Exists(path))
		{
			var text = System.IO.File.ReadAllText(path);
			System.IO.File.Delete(path);
			return text;
		}
		if (!string.IsNullOrEmpty(Config.Singleton.SelfUpdating.RedirectUri))
		{
			return Config.Singleton.SelfUpdating.RedirectUri;
		}
		return null;
	}
}
