var branch = GetArg(1, "new-engine");

Warn($"Branch: {branch}");

DotNet.Run("build", PathEnquotes(Home, "tools", "depot", "DepotDownloader"));
DotNet.Run("build", PathEnquotes(Home, "src", "Carbon.Tools", "Carbon.Publicizer"));

Log("Downloading Ferrite Rust files..");
DotNet.Run("run", "--no-build", "--project", PathEnquotes(Home, "tools", "depot", "DepotDownloader"),
	"-os", "windows",
	"-validate",
	"-app 258550",
	"-branch", branch,
	"-filelist", PathEnquotes(Home, "tools", "helpers", "258550_ferrite_refs.txt"),
	"-dir", PathEnquotes(Home, "rust", "ferrite"));

var hash = Files.Hash(Path(Home, "rust", "ferrite", "bin", "Assembly-CSharp.dll")).ToString();
Files.Create(Path(Home, "rust", "ferrite", "bin", ".hash"), hash);
Log($"Assembly-CSharp = {hash} [hash]");

DotNet.Run("run", "--no-build", "--project", PathEnquotes(Home, "src", "Carbon.Tools", "Carbon.Publicizer"),
	PathEnquotes(Home, "rust", "ferrite", "bin"));