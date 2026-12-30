namespace Carbon.WebPanel;

#pragma warning disable IDE0051

/// <summary>Hooks and commands of the web control panel.</summary>
[Info("WebPanelCore", "Carbon Community", "1.0.0")]
[Description("Web control panel: hooks and commands.")]
public partial class WebPanelCore : VanillaPlugin
{
	public override bool ManualCommands => true;

	private void OnServerInitialized()
	{
		EntitySupport.Load();
		WebControlPanel.ServerInit();
		InstallMapReports();
	}

	private void OnPlayerChat(BasePlayer player, string message, ConVar.Chat.ChatChannel channel)
	{
		WebControlPanel.OnPlayerChat(player, message, channel);
	}

	private void OnPluginLoaded(Plugin plugin)
	{
		WebControlPanel.SendPluginsToAllConnections();
	}

	private void OnPluginUnloaded(Plugin plugin)
	{
		WebControlPanel.SendPluginsToAllConnections();
	}
}
