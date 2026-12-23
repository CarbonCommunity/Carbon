namespace Carbon.WebPanel;

/// <summary>
/// Entry point of the web control panel package, loaded by Carbon.Bootstrap before Carbon.dll when present.
/// </summary>
public class WebPanelPackage : ICarbonComponent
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

		CorePlugin.ShuttingDown += WebControlPanel.Shutdown;
		CorePlugin.ChatRecorded += WebControlPanel.OnChatRecorded;

		Services.Events.Subscribe(CarbonEvent.HookValidatorRefreshed, _ => InstallCore());
		Services.Events.Subscribe(CarbonEvent.CarbonStartupComplete, _ => WebControlPanel.Init());

		Logger.Log("Loaded web control panel package");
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

	/// <summary>Adds the plugin with the hooks and commands of the panel.</summary>
	private static void InstallCore()
	{
		if (ModLoader.FindPlugin(nameof(WebPanelCore)) != null)
		{
			return;
		}

		if (ModLoader.InitializePlugin(typeof(WebPanelCore), out var plugin, Community.Runtime.Core.Package, precompiled: true))
		{
			plugin.IsCorePlugin = true;

			ModLoader.ProcessCommands(typeof(WebPanelCore), plugin, prefix: "c");
			ModLoader.ProcessCommands(typeof(WebPanelCore), plugin, prefix: "carbon", hidden: true);
		}
	}
}
