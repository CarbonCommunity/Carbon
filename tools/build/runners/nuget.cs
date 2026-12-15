var version = GetArg(1);

Warn($"Version: {version}");

DotNet.WorkingDirectory(Path(Home, "src"));
DotNet.Run("pack", "-o", PathEnquotes(Home, "src", ".nugets"), 
	"-c", "Release", $"/p:PackageVersion={version}", "--no-build");
