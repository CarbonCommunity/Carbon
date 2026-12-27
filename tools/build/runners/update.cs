// update.cs [steam branch] [-unity]: Unity's branch and its Ferrite counterpart, only Unity's with -unity, only Ferrite's when given one
var branch = GetArg(1);
if (string.IsNullOrEmpty(branch) || branch.StartsWith('-'))
{
	branch = Carbon.Runner.RustBranches.Unity;
}

var ferriteOnly = Carbon.Runner.RustBranches.IsFerrite(branch);
var unityOnly = !ferriteOnly && HasArg("-unity");
var ferriteBranch = ferriteOnly ? branch : Carbon.Runner.RustBranches.GetFerrite(branch);

if (!ferriteOnly)
{
	Warn($"Branch: {branch}");
}
if (!unityOnly)
{
	Warn($"Ferrite Branch: {ferriteBranch}");
}

DotNet.Run("build", PathEnquotes(Home, "tools", "depot", "DepotDownloader"));
DotNet.Run("build", PathEnquotes(Home, "src", "Carbon.Tools", "Carbon.Publicizer"));

System.Threading.Tasks.Task.WaitAll(
	System.Threading.Tasks.Task.Run(() => DownloadUnity("windows")),
	System.Threading.Tasks.Task.Run(() => DownloadUnity("linux")),
	System.Threading.Tasks.Task.Run(() => DownloadFerrite("windows")),
	System.Threading.Tasks.Task.Run(() => DownloadFerrite("linux"))
);

void DownloadUnity(string platform)
{
	if (ferriteOnly)
	{
		return;
	}

	DownloadRustFiles(platform, platform, branch, "258550_refs.txt", Path("RustDedicated_Data", "Managed"));
}

void DownloadFerrite(string platform)
{
	if (unityOnly)
	{
		return;
	}

	var folder = $"{platform}_ferrite";
	Directories.Delete(Path(Home, "rust", folder));
	DownloadRustFiles(folder, platform, ferriteBranch, "258550_ferrite_refs.txt", "bin");
}

void DownloadRustFiles(string folder, string platform, string steamBranch, string fileList, string managed)
{
	Log($"Downloading {folder} Rust files [{steamBranch}]..");
	DotNet.Run("run", "--no-build", "--project", PathEnquotes(Home, "tools", "depot", "DepotDownloader"),
		"-os", platform,
		"-validate",
		"-app 258550",
		"-branch", steamBranch,
		"-filelist", PathEnquotes(Home, "tools", "helpers", fileList),
		"-dir", PathEnquotes(Home, "rust", folder));

	var hash = Files.Hash(Path(Home, "rust", folder, managed, "Assembly-CSharp.dll")).ToString();
	Files.Create(Path(Home, "rust", folder, managed, ".hash"), hash);
	Log($"Assembly-CSharp = {hash} [{folder} hash]");

	DotNet.Run("run", "--no-build", "--project", PathEnquotes(Home, "src", "Carbon.Tools", "Carbon.Publicizer"),
		PathEnquotes(Home, "rust", folder, managed));
}
