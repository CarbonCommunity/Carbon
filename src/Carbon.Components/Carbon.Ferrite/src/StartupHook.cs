using System;
using System.IO;
using System.Reflection;
using Carbon.Loader;

// Runs before the server's Main (set by RustCarbonDedicated); Carbon itself starts from the patched Bootstrap.Init_Tier0
internal static class StartupHook
{
	public static void Initialize()
	{
		try
		{
			if (Launcher.IsDisabled())
			{
				Console.WriteLine("[Carbon] Disabled with -carbon.disable");
				return;
			}

			if (!Launcher.LoadsPatchedAssemblies())
			{
				Console.Error.WriteLine("[Carbon] Rust's assemblies don't load from carbon/ferrite/patched: start the server with RustCarbonDedicated.");
				return;
			}

			FrameworkResolver.Install(Launcher.ManagedFolder);

			var entrypoint = Assembly.LoadFrom(Path.Combine(Launcher.ManagedFolder, "Carbon.Startup.dll")).GetType("Startup.Entrypoint", true);
			entrypoint!.GetMethod("Attach", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine($"[Carbon] Failed starting Carbon: {(ex as TargetInvocationException)?.InnerException ?? ex}");
		}
	}
}
