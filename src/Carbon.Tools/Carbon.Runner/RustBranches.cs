namespace Carbon.Runner;

/// <summary>Rust's Steam branches and Carbon's release channel of the current git branch, or the ones of `main` when it has none.</summary>
public static class RustBranches
{
	private const string Fallback = "main";
	private const string TagEnding = "_build";

	private record Branch(string Unity, string Define, string Tag);

	private static readonly Dictionary<string, Branch> Branches = new(StringComparer.OrdinalIgnoreCase)
	{
		["main"] = new("release", "EDGE", "edge_build"),
		["experimental"] = new("release", "EXPERIMENTAL", "experimental_build"),
		["production"] = new("release", "PROD", "production_build"),
		["rust_beta/release"] = new("release", "RUST_RELEASE", "rustbeta_release_build"),
		["rust_beta/staging"] = new("staging", "RUST_STAGING", "rustbeta_staging_build"),
		["rust_beta/aux01"] = new("aux01", "RUST_AUX01", "rustbeta_aux01_build"),
		["rust_beta/aux02"] = new("aux02", "RUST_AUX02", "rustbeta_aux02_build"),
		["rust_beta/aux03"] = new("aux03", "RUST_AUX03", "rustbeta_aux03_build"),
		["rust_beta/aux04"] = new("aux04", "RUST_AUX04", "rustbeta_aux04_build")
	};

	public static string Unity => Current.Unity;
	public static string Ferrite => GetFerrite(Unity);
	public static string Define => Current.Define;
	public static string Tag => Current.Tag;
	public static string FerriteTag => Tag[..^TagEnding.Length] + "_ferrite" + TagEnding;

	/// <summary>Ferrite counterpart of a Unity branch, or the one of `main` when it has none.</summary>
	public static string GetFerrite(string unity)
	{
		return unity switch
		{
			"public" => "new-engine",
			"release" => "new-engine-release",
			"staging" => "new-engine-staging",
			_ => GetFerrite(Branches[Fallback].Unity)
		};
	}

	/// <summary>Whether a Steam branch is one of Ferrite's.</summary>
	public static bool IsFerrite(string branch) => branch.StartsWith("new-engine", StringComparison.OrdinalIgnoreCase);

	private static Branch Current => Branches.GetValueOrDefault(GetGitBranch(), Branches[Fallback]);

	private static string GetGitBranch()
	{
		var git = new Executors.Git();
		git.SetQuiet(true);
		return git.RunOutput("branch", "--show-current").Trim();
	}
}
