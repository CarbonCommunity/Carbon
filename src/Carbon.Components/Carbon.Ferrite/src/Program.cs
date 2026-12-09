using System;
using System.IO;
using System.Reflection;

namespace Carbon.Loader;

// RustCarbonDedicated's prepare step: self-updates and patches into carbon/ferrite/patched; non-zero stops the server starting
public static class Program
{
	public static int Main(string[] args)
	{
		try
		{
			FrameworkResolver.Install(Launcher.ManagedFolder, Launcher.ServerFolder);

			var entrypoint = Assembly.LoadFrom(Path.Combine(Launcher.ManagedFolder, "Carbon.Preloader.dll")).GetType("Doorstop.Entrypoint", true);
			entrypoint!.GetMethod("Start", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);

			return Environment.ExitCode;
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine($"[Carbon] Failed preparing Carbon: {(ex as TargetInvocationException)?.InnerException ?? ex}");
			return 1;
		}
	}
}
