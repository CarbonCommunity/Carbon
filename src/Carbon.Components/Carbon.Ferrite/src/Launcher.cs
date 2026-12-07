using System;
using System.IO;
using System.Linq;

namespace Carbon.Loader;

// Paths and checks shared with RustCarbonDedicated (src/Carbon.Launcher)
public static class Launcher
{
	public static string ManagedFolder { get; } = Path.GetDirectoryName(typeof(Launcher).Assembly.Location)!;

	public static string PatchedFolder { get; } = Path.GetFullPath(Path.Combine(ManagedFolder, "..", "ferrite", "patched"));

	public static string ServerFolder { get; } = Path.GetFullPath(Path.Combine(ManagedFolder, "..", "..", "bin"));

	public static bool IsDisabled()
	{
		return Environment.GetCommandLineArgs().Any(x => x.Equals("-carbon.disable", StringComparison.OrdinalIgnoreCase));
	}

	// Whether the launcher pointed Assembly-CSharp at Carbon's patched copy
	public static bool LoadsPatchedAssemblies()
	{
		var patched = Path.Combine(PatchedFolder, "Assembly-CSharp.dll");
		var trusted = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty;

		return trusted.Split(Path.PathSeparator).Any(x => string.Equals(Path.GetFullPath(x), patched, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
	}
}
