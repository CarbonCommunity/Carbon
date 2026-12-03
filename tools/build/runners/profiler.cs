var target = GetArg(1, "Debug");
var defines = GetArg(2);
var version = GetVariable("VERSION");
var cargoTarget = target.Equals("Debug") || target.Equals("DebugUnix") || target.Equals("Minimal") || target.Equals("MinimalUnix") ? "release" : "prod";
var isUnix = target.Contains("Unix");
var noArchive = HasArg("-noarchive");

DotNet.ExitOnError(true);
var project = PathEnquotes(Home, "src", "Carbon.Profiler", "Carbon.Profiler.csproj");
var solutionDir = $"/p:SolutionDir=\"{Path(Home, "src")}/\"";
var platform = "/p:Platform=x64";
DotNet.Run("restore", project, solutionDir, platform);
DotNet.Run("clean", project, "--configuration", target, solutionDir, platform);
DotNet.Run("build", project, "--configuration", target, "--no-restore", solutionDir, platform,
	$"/p:UserConstants=\"{defines}\"", $"/p:UserVersion=\"{version}\"");

var tos = isUnix ? "Linux" : "Windows";

if(isUnix)
{
	Files.Copy(Path(Home, "src", "Carbon.Native", "target", "x86_64-unknown-linux-gnu", cargoTarget, "libCarbonNative.so"), Path(Home, "release", ".tmp", target, "profiler", "native"));

	if(!noArchive)
	{
		Archive.Tar(Path(Home, "release", ".tmp", target, "profiler"), Path(Home, "release", $"Carbon.{tos}.Profiler.tar.gz"));
	}
}
else
{
	Files.Copy(Path(Home, "src", "Carbon.Native", "target", "x86_64-pc-windows-gnu", cargoTarget, "CarbonNative.dll"), Path(Home, "release", ".tmp", target, "profiler", "native"));

	if(!noArchive)
	{
		Archive.Zip(Path(Home, "release", ".tmp", target, "profiler"), Path(Home, "release", $"Carbon.{tos}.Profiler.zip"));
	}
}

