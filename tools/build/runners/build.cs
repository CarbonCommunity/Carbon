var target = GetArg(1, "Debug");
var defines = GetArg(2);
var tag = GetArg(3, "edge_build");
var version = GetVariable("VERSION");
var cargoTarget = target.Equals("Debug") || target.Equals("DebugUnix") || target.Equals("Minimal") || target.Equals("MinimalUnix") ? "release" : "prod";
var isUnix = target.Contains("Unix");
var noArchive = HasArg("-noarchive");

// "Carbon Vanilla": leaves out the Oxide compatibility package and generated Oxide hooks
var vanilla = HasArg("-vanilla");
var ferrite = HasArg("-ferrite");
var flavor = (ferrite ? ".Ferrite" : string.Empty) + (vanilla ? ".Vanilla" : string.Empty);
var solution = ferrite ? PathEnquotes(Home, "src", "Carbon.Ferrite.slnf") : PathEnquotes(Home, "src");
var output = target + flavor;

var noClean = !HasArg("-clean");
var noRestore = HasArg("-norestore");
if (HasArg("-restore"))
{
	noRestore = false;
}
var buildVerbosity = "minimal";

Run(Path(Home, "tools", "build", "runners", "git.cs"), tag);

var temp = Path(Home, "src", ".tmp");
System.IO.File.WriteAllText(Path(Home, "src", "Carbon.Components", "Carbon.Common", "src", "Carbon", "Build.cs"),
	System.IO.File.ReadAllText(Path(Home, "src", "Carbon.Components", "Carbon.Common", "src", "Carbon", "Build.cs.template"))
		.Replace("[GIT_BRANCH]", System.IO.File.ReadAllText(Path(temp, ".gitbranch")))
		.Replace("[GIT_AUTHOR]", System.IO.File.ReadAllText(Path(temp, ".gitauthor")))
		.Replace("[GIT_COMMENT]", System.IO.File.ReadAllText(Path(temp, ".gitcomment")))
		.Replace("[GIT_DATE]", System.IO.File.ReadAllText(Path(temp, ".gitdate")))
		.Replace("[GIT_TAG]", string.IsNullOrEmpty(tag) ? System.IO.File.ReadAllText(Path(temp, ".gittag")) : tag)
		.Replace("[GIT_HASH_SHORT]", System.IO.File.ReadAllText(Path(temp, ".gitchs")))
		.Replace("[GIT_HASH_LONG]", System.IO.File.ReadAllText(Path(temp, ".gitchl")))
		.Replace("[GIT_URL]", System.IO.File.ReadAllText(Path(temp, ".giturl")) + "/commit/" + System.IO.File.ReadAllText(Path(temp, ".gitchl"))));

Warn($"Tag: {tag}");
Warn($"Flavor: {(vanilla ? "Carbon Vanilla" : "Carbon")}{(ferrite ? " for Ferrite" : string.Empty)}");
Warn($"Target: {target}");
Warn($"Defines: {defines ?? "N/A"}");
Warn($"Version: {version ?? "N/A"}");
Warn($"Cargo Target: {cargoTarget}");
Warn($"Clean: {(noClean ? "Skip" : "Run")}");
Warn($"Restore: {(noRestore ? "Skip" : "Run")}");
Warn($"Verbosity: {buildVerbosity}");

if (!noClean)
{
	Directories.Delete(Path(Home, "release", ".tmp", output));
	Files.Delete(Path(Home, "release", $"Carbon.{output}.tar.gz"));
}

DotNet.ExitOnError(true);
if (!noClean)
{
	DotNet.Run("clean", solution, "--configuration", target, "--verbosity", buildVerbosity, $"/p:CarbonFerrite={ferrite.ToString().ToLower()}");
}
if (noRestore)
{
	DotNet.Run("build", solution, "--configuration", target, "--verbosity", buildVerbosity, "--no-restore",
		$"/p:UserConstants=\"{defines}\"", $"/p:UserVersion=\"{version}\"", $"/p:CarbonTag=\"{tag}\"", $"/p:CarbonVanilla={vanilla.ToString().ToLower()}", $"/p:CarbonFerrite={ferrite.ToString().ToLower()}");
}
else
{
	DotNet.Run("build", solution, "--configuration", target, "--verbosity", buildVerbosity,
		$"/p:UserConstants=\"{defines}\"", $"/p:UserVersion=\"{version}\"", $"/p:CarbonTag=\"{tag}\"", $"/p:CarbonVanilla={vanilla.ToString().ToLower()}", $"/p:CarbonFerrite={ferrite.ToString().ToLower()}");
}

Files.Copy(Path(Home, "tools", "helpers", "Carbon.targets"), Path(Home, "release", ".tmp", output, "Carbon.targets"));
Files.Copy(Path(Home, "src", "Carbon.Tools", "Carbon.CompilerPolyfills.Generator", "bin", target, "netstandard2.0", "Carbon.CompilerPolyfills.Generator.dll"), Path(Home, "release", ".tmp", output, "carbon", "managed", "Carbon.CompilerPolyfills.Generator.dll"));
Files.Delete(Path(Home, "release", ".tmp", output, "carbon", "managed", "Carbon.Polyfills.dll"));
Files.Delete(Path(Home, "release", ".tmp", output, "carbon", "managed", "Carbon.Polyfills.xml"));

var tos = isUnix ? "Linux" : "Windows";
var finalTarget = target.Replace("Unix", string.Empty);

Files.DeleteContains(Path(Home, "release", ".tmp", output, "carbon", "managed", "lib"), "carbon");
Directories.Delete(Path(Home, "release", ".tmp", output, "profiler"));

if (ferrite)
{
	// NativeAOT can't cross-compile between OSes: published here on the target's OS, by CI's launcher job otherwise
	var launcher = isUnix ? "RustCarbonDedicated" : "RustCarbonDedicated.exe";
	var launcherRid = isUnix ? "linux-x64" : "win-x64";
	var launcherProject = Path(Home, "src", "Carbon.Launcher", "Carbon.Launcher.csproj");
	var launcherBuild = Path(Home, "src", "Carbon.Launcher", "bin", "Release", "net11.0", launcherRid, "publish", launcher);

	if (string.IsNullOrEmpty(GetVariable("CARBON_LAUNCHER_PREBUILT")) && isUnix == !OperatingSystem.IsWindows())
	{
		DotNet.Run("publish", launcherProject, "--runtime", launcherRid, "--configuration", "Release", "--verbosity", buildVerbosity);
	}

	Directories.Delete(Path(Home, "release", ".tmp", output, "HarmonyMods"));

	if (!Files.Exists(launcherBuild))
	{
		Error($"No {launcher} at '{launcherBuild}': publish src/Carbon.Launcher for {launcherRid} on {(isUnix ? "Linux" : "Windows")}");
		Environment.Exit(1);
	}

	Files.Copy(launcherBuild, Path(Home, "release", ".tmp", output, launcher));

	var archive = Path(Home, "release", $"Carbon.{tos}.{finalTarget}{flavor}.{(isUnix ? "tar.gz" : "zip")}");
	if (!noArchive)
	{
		if (isUnix)
		{
			Archive.Tar(Path(Home, "release", ".tmp", output), archive);
		}
		else
		{
			Archive.Zip(Path(Home, "release", ".tmp", output), archive);
		}
	}
}
else if (isUnix)
{
	Files.Copy(Path(Home, "tools", "helpers", "carbon.sh"), Path(Home, "release", ".tmp", output));
	Files.Copy(Path(Home, "tools", "helpers", "environment.sh"), Path(Home, "release", ".tmp", output, "carbon", "tools"));
	Files.Copy(Path(Home, "tools", "unitydoorstop", "linux", "x64", "libdoorstop.so"), Path(Home, "release", ".tmp", output));
	Files.Copy(Path(Home, "src", "Carbon.Native", "target", "x86_64-unknown-linux-gnu", cargoTarget, "libCarbonNative.so"), Path(Home, "release", ".tmp", output, "carbon", "native"), optional: true);

	if (!noArchive)
	{
		Archive.Tar(Path(Home, "release", ".tmp", output), Path(Home, "release", $"Carbon.{tos}.{finalTarget}{flavor}.tar.gz"));
	}
}
else
{
	Files.Copy(Path(Home, "tools", "helpers", "doorstop_config.ini"), Path(Home, "release", ".tmp", output));
	Files.Copy(Path(Home, "tools", "unitydoorstop", "windows", "x64", "doorstop.dll"), Path(Home, "release", ".tmp", output, "winhttp.dll"));
	Files.Copy(Path(Home, "src", "Carbon.Native", "target", "x86_64-pc-windows-gnu", cargoTarget, "CarbonNative.dll"), Path(Home, "release", ".tmp", output, "carbon", "native"), optional: true);

	if (!noArchive)
	{
		Archive.Zip(Path(Home, "release", ".tmp", output), Path(Home, "release", $"Carbon.{tos}.{finalTarget}{flavor}.zip"));
	}
}
