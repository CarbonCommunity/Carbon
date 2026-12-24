namespace Carbon.WebPanel;

public partial class WebPanelCore
{
	[ConsoleCommand("webpanel.loadcfg", "Loads the Carbon WebControlPanel configuration (refreshes authorization accounts)")]
	[AuthLevel(2)]
	private void LoadWebControlPanelConfig(ConsoleSystem.Arg arg)
	{
		WebControlPanel.LoadConfig();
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

	[ConsoleCommand("webpanel.setpasswords", "Should accounts from before signing in with Steam still get into the WebControlPanel with their password")]
	[AuthLevel(2)]
	private void SetWebControlPanelPasswords(ConsoleSystem.Arg arg)
	{
		if (arg.HasArgs(1))
		{
			WebControlPanel.config.AllowPasswords = arg.GetBool(0, WebControlPanel.config.AllowPasswords);
			WebControlPanel.SaveConfig();
			WebControlPanel.RestartServer();
		}
		arg.ReplyWith(WebControlPanel.config.AllowPasswords ? $"Passwords work for {WebControlPanel.config.WebAccounts.Length} accounts" : "Passwords are off, everyone signs in with Steam");
	}

	[ConsoleCommand("webpanel.setport", "Update the WebControlPanel server port")]
	[AuthLevel(2)]
	private void SetWebControlPanelPort(ConsoleSystem.Arg arg)
	{
		WebControlPanel.config.BridgeServer.Port = arg.GetInt(0, WebControlPanel.config.BridgeServer.Port);
		WebControlPanel.SaveConfig();
		WebControlPanel.RestartServer();
	}

	[ConsoleCommand("webpanel.setenabled", "Should the WebControlPanel server be started/stopped")]
	[AuthLevel(2)]
	private void TryToggleWebControlPanelServer(ConsoleSystem.Arg arg)
	{
		WebControlPanel.config.Enabled = arg.GetBool(0, false);
		WebControlPanel.SaveConfig();
		WebControlPanel.RestartServer();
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
