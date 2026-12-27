using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Ferrite.Mods;

[assembly: Preloader(typeof(Carbon.Loader.Preloader))]

namespace Carbon.Loader;

// <server>/preload/Carbon.Ferrite.dll: Ferrite's Doorstop. Starts Carbon.Preloader from carbon/managed (self-update, then
// Carbon.Startup), which registers Carbon's patches of Rust's assemblies; Carbon itself starts from the patched Bootstrap.Init_Tier0.
public sealed class Preloader : IPreloader
{
	private const string ContextKey = "Carbon.PreloadContext";

	public void Preload(PreloadContext context)
	{
		if (context.Arguments.Any(x => x.Equals("-carbon.disable", StringComparison.OrdinalIgnoreCase)))
		{
			context.Log("Disabled with -carbon.disable");
			return;
		}

		var root = context.InstallRoot ?? Path.GetFullPath(Path.Combine(context.Folder, ".."));
		var managed = Path.Combine(root, "carbon", "managed");
		var entry = Path.Combine(managed, "Carbon.Preloader.dll");

		if (!File.Exists(entry))
		{
			context.LogError($"Carbon isn't installed: no '{entry}'. The server starts without Carbon.");
			return;
		}

		UnityInstall.Clean(root, context.Log, context.LogError);
		FrameworkResolver.Install(managed);
		AppDomain.CurrentDomain.SetData(ContextKey, context);

		try
		{
			var entrypoint = Assembly.LoadFrom(entry).GetType("Doorstop.Entrypoint", true);
			entrypoint!.GetMethod("Start", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
		}
		catch (TargetInvocationException ex) when (ex.InnerException != null)
		{
			throw new Exception("Carbon failed starting", ex.InnerException);
		}

		if (Environment.ExitCode != 0)
		{
			throw new Exception("Carbon failed starting (see above). Start the server with --no-preload, or remove preload/Carbon.Ferrite.dll, to run it without Carbon.");
		}
	}
}
