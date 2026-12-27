namespace Carbon.Components;

/// <summary>
/// Entry point of the package for maps made for Carbon, loaded by Carbon.Bootstrap before Carbon.dll when present.
/// </summary>
public class MapPackage : ICarbonComponent
{
	public static bool IsLoaded { get; private set; }

	public void Awake(EventArgs args)
	{
	}

	public void OnLoaded(EventArgs args)
	{
		if (IsLoaded)
		{
			return;
		}

		IsLoaded = true;

		Services.Events.Subscribe(CarbonEvent.HookValidatorRefreshed, _ => InstallCore());

		Logger.Log("Loaded map package");
	}

	public void OnUnloaded(EventArgs args)
	{
	}

	public void OnEnable(EventArgs args)
	{
	}

	public void OnDisable(EventArgs args)
	{
	}

	/// <summary>Adds the plugin with the patches and commands, before the world gets loaded.</summary>
	private static void InstallCore()
	{
		if (ModLoader.FindPlugin(nameof(MapCore)) != null)
		{
			return;
		}

		Community.Runtime.HookManager.LoadHooksFromType(typeof(MapHooks));

		if (ModLoader.InitializePlugin(typeof(MapCore), out var plugin, Community.Runtime.Core.Package, precompiled: true))
		{
			plugin.IsCorePlugin = true;
			MapCore.Current = (MapCore)plugin;

			ModLoader.ProcessCommands(typeof(MapCore), plugin, prefix: "c");
			ModLoader.ProcessCommands(typeof(MapCore), plugin, prefix: "carbon", hidden: true);
		}
	}
}
