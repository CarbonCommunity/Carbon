using Carbon.Projects.Oxide;
using Carbon.Utility;

namespace Carbon.Validation;

/// <summary>
///     Fits an OPJ made for one build of the game (Unity) to another (Ferrite) without touching the
///     file, so both share a single list of hooks. Hooks that can't be placed with confidence are left
///     out together with everything stacked on them, rather than patched into the wrong spot.
/// </summary>
internal static class OpjPorter
{
	public static Oxide Port(Oxide project, string inputFile, string managedFolder, string sourceManagedFolder)
	{
		if (!Directory.Exists(sourceManagedFolder))
		{
			throw new Exception($"Managed directory to port from not found: {sourceManagedFolder}");
		}

		using var checker = new OpjChecker(new OpjCheckOptions(managedFolder, sourceManagedFolder, true));
		var report = checker.Check(project);
		var fixer = new OpjFixer(inputFile);
		var portedHooks = fixer.Apply(report);

		var unplaced = report.Hooks
			.Where(x => x.Severity == OpjIssueSeverity.NeedsHuman || x.Diagnostics.Any(d => d.Severity == OpjIssueSeverity.AutoFixable && !d.Applied))
			.DistinctBy(x => x.Name)
			.ToDictionary(x => x.Name, x => x.Diagnostics.OrderByDescending(d => d.Severity).First().Message, StringComparer.Ordinal);

		var ported = Path.GetTempFileName();
		try
		{
			fixer.Write(ported);
			project = Oxide.Load(ported);
		}
		finally
		{
			File.Delete(ported);
		}

		LeaveOutStacked(project, unplaced);
		foreach (var manifest in project.Manifests)
		{
			manifest.Hooks.RemoveAll(x => unplaced.ContainsKey(x.Hook.Name));
		}

		var prefix = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" ? "::warning::" : string.Empty;
		foreach (var (name, reason) in unplaced)
		{
			Logger.None($"{prefix}{name} left out, it could not be placed: {reason}");
		}

		Logger.None($">> hooks ported:{portedHooks} left out:{unplaced.Count}");
		return project;
	}

	private static void LeaveOutStacked(Oxide project, Dictionary<string, string> unplaced)
	{
		var hooks = project.Manifests.SelectMany(x => x.Hooks).Select(x => x.Hook).ToList();
		for (var found = unplaced.Count > 0; found;)
		{
			found = false;
			foreach (var hook in hooks)
			{
				if (!string.IsNullOrEmpty(hook.BaseHookName) && unplaced.ContainsKey(hook.BaseHookName)
				    && unplaced.TryAdd(hook.Name, $"it builds on '{hook.BaseHookName}'"))
				{
					found = true;
				}
			}
		}
	}
}
