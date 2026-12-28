namespace Carbon.WebPanel;

public partial class WebPanelCore
{
	/// <summary>Replies with the reason the panel is on but couldn't start.</summary>
	private static bool ReplyWithProblem(ConsoleSystem.Arg arg)
	{
		if (!WebControlPanel.config.Enabled || WebControlPanel.config.ShouldStartServer(out var reason))
		{
			return false;
		}
		arg.ReplyWith($"WebControlPanel couldn't start: {reason}");
		return true;
	}

	[ConsoleCommand("webpanel.loadcfg", "Loads the Carbon WebControlPanel configuration (refreshes authorization accounts)")]
	[AuthLevel(2)]
	private void LoadWebControlPanelConfig(ConsoleSystem.Arg arg)
	{
		WebControlPanel.LoadConfig();
		ReplyWithProblem(arg);
	}

	[ConsoleCommand("webpanel.savecfg", "Saves the Carbon WebControlPanel configuration")]
	[AuthLevel(2)]
	private void SaveWebControlPanelConfig(ConsoleSystem.Arg arg)
	{
		WebControlPanel.SaveConfig();
	}

	[ConsoleCommand("webpanel.setowner", "Makes a Steam ID the owner of the WebControlPanel, who can do everything there and adds the other accounts. Prints the owner without one")]
	[AuthLevel(2)]
	private void SetWebControlPanelOwner(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs(1))
		{
			arg.ReplyWith(string.IsNullOrEmpty(WebControlPanel.config.Owner) ? "The WebControlPanel has no owner" : $"Owner of the WebControlPanel: {WebControlPanel.config.Owner}");
			return;
		}

		var steamId = arg.GetString(0).Trim();
		if (!SteamSignIn.IsSteamId(steamId))
		{
			arg.ReplyWith("That isn't a Steam ID. It has 17 digits and starts with 7656119");
			return;
		}
		WebControlPanel.SetOwner(steamId);
		arg.ReplyWith($"{steamId} is the owner of the WebControlPanel now");
	}

	[ConsoleCommand("webpanel.setport", "Update the WebControlPanel server port")]
	[AuthLevel(2)]
	private void SetWebControlPanelPort(ConsoleSystem.Arg arg)
	{
		WebControlPanel.config.BridgeServer.Port = arg.GetInt(0, WebControlPanel.config.BridgeServer.Port);
		WebControlPanel.SaveConfig();
		WebControlPanel.RestartServer();
		ReplyWithProblem(arg);
	}

	[ConsoleCommand("webpanel.setenabled", "Should the WebControlPanel server be started/stopped")]
	[AuthLevel(2)]
	private void TryToggleWebControlPanelServer(ConsoleSystem.Arg arg)
	{
		WebControlPanel.config.Enabled = arg.GetBool(0, false);
		WebControlPanel.SaveConfig();
		WebControlPanel.RestartServer();
		ReplyWithProblem(arg);
	}

	[ConsoleCommand("webpanel.setrelay", "Turns the relay on or off, so the WebControlPanel works without an open port. Prints the server's ID")]
	[AuthLevel(2)]
	private void SetWebControlPanelRelay(ConsoleSystem.Arg arg)
	{
		var relay = WebControlPanel.config.Relay;
		if (arg.HasArgs(1))
		{
			relay.Enabled = arg.GetBool(0, relay.Enabled);
			WebControlPanel.SaveConfig();
			WebControlPanel.RestartServer();
		}

		var key = WebControlPanel.GetRelayKey();
		if (key == null)
		{
			arg.ReplyWith(relay.Enabled ? "The relay is on, but can't be used" : "The relay is off");
			return;
		}
		if (ReplyWithProblem(arg))
		{
			return;
		}
		var state = !WebControlPanel.config.Enabled ? "The panel itself is off, turn it on with c.webpanel.setenabled true"
			: WebControlPanel.server?.Relay?.IsConnected ?? false ? "Connected"
			: "Connecting";
		arg.ReplyWith($"ID for the Control Panel: {key.Id}\n{state}");
	}

	[CommandVar("webpanel.connected", "Is the WebControlPanel server connected")]
	[AuthLevel(2)]
	private bool IsWebControlPanelServerConnected => WebControlPanel.server?.IsConnected() ?? false;

	[ConsoleCommand("webpanel.clients", "Print all WebControlPanel clients")]
	[AuthLevel(2)]
	private void GetWebControlPanelClients(ConsoleSystem.Arg arg)
	{
		if (!IsWebControlPanelServerConnected)
		{
			arg.ReplyWith("The WebControlPanel server isn't connected");
			return;
		}

		using var table = new StringTable("id", "address", "account", "steamid");
		for(int i = 0; i < WebControlPanel.server.ConnectionsList.Count; i++)
		{
			var connection = WebControlPanel.server.ConnectionsList[i];
			table.AddRow($"{connection.Id}", $"{connection.Socket.ConnectionInfo.ClientIpAddress}:{connection.Socket.ConnectionInfo.ClientPort}", (connection.Reference as WebControlPanel.Account)?.Name ?? "Signing in", (connection.Reference as WebControlPanel.Account)?.SteamId ?? string.Empty);
		}
		arg.ReplyWith(table.ToStringMinimal());
	}
}
