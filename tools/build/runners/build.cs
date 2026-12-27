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

// "auto" uses the release channel of the git branch
if (defines == "auto")
{
	defines = Carbon.Runner.RustBranches.Define;
}
if (tag == "auto")
{
	tag = ferrite ? Carbon.Runner.RustBranches.FerriteTag : Carbon.Runner.RustBranches.Tag;
}

var flavor = (ferrite ? ".Ferrite" : string.Empty) + (vanilla ? ".Vanilla" : string.Empty);
var solution = ferrite ? PathEnquotes(Home, "src", "Carbon.Ferrite.slnf") : PathEnquotes(Home, "src");
var output = target + flavor;

if (ferrite && !Files.Exists(Path(Home, "rust", isUnix ? "linux_ferrite" : "windows_ferrite", "bin", "Ferrite.Mods.Preload.dll")))
{
	if (HasArg("-optional"))
	{
		Warn("Skipping Carbon for Ferrite: its Rust files are missing or have no preloader (Ferrite.Mods.Preload.dll)");
		Exit(0);
	}

	Error("The Rust files for Ferrite are missing or have no preloader (Ferrite.Mods.Preload.dll), which Carbon starts from. Run update for a Rust branch that has it");
	Environment.Exit(1);
}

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
// Rider only watches imports that exist when the project opens.
var extensionReferences = Path(Home, "release", ".tmp", output, "carbon", "developer", "extension_references");
Directories.Create(extensionReferences);
System.IO.File.WriteAllText(Path(extensionReferences, "References.props"), "<Project />");
Files.Copy(Path(Home, "src", "Carbon.Tools", "Carbon.CompilerPolyfills.Generator", "bin", target, "netstandard2.0", "Carbon.CompilerPolyfills.Generator.dll"), Path(Home, "release", ".tmp", output, "carbon", "managed", "Carbon.CompilerPolyfills.Generator.dll"));
Files.Delete(Path(Home, "release", ".tmp", output, "carbon", "managed", "Carbon.Polyfills.dll"));
Files.Delete(Path(Home, "release", ".tmp", output, "carbon", "managed", "Carbon.Polyfills.xml"));

var tos = isUnix ? "Linux" : "Windows";
var finalTarget = target.Replace("Unix", string.Empty);

Files.DeleteContains(Path(Home, "release", ".tmp", output, "carbon", "managed", "lib"), "carbon");
Directories.Delete(Path(Home, "release", ".tmp", output, "profiler"));

if (ferrite)
{
	Directories.Delete(Path(Home, "release", ".tmp", output, "HarmonyMods"));

	if (!Files.Exists(Path(Home, "release", ".tmp", output, "preload", "Carbon.Ferrite.dll")))
	{
		Error("No preload/Carbon.Ferrite.dll in the Ferrite build");
		Environment.Exit(1);
	}

	if (isUnix)
	{
		Files.Copy(Path(Home, "tools", "helpers", "carbon.ferrite.sh"), Path(Home, "release", ".tmp", output, "carbon.sh"));
		Files.Copy(Path(Home, "tools", "helpers", "environment.ferrite.sh"), Path(Home, "release", ".tmp", output, "carbon", "tools", "environment.sh"));
	}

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
