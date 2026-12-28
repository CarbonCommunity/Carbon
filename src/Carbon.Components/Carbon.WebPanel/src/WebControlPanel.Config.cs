using Facepunch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Carbon;

public static partial class WebControlPanel
{
	public static void LoadConfig()
	{
		var configFile = Defines.GetWebPanelConfigFile();
		if (!File.Exists(configFile))
		{
			SaveConfig();
			RefreshOwner();
			return;
		}
		var text = File.ReadAllText(configFile);
		config = JsonConvert.DeserializeObject<Config>(text) ?? new();
		WarnAboutOldAccounts(text);
		config.Accounts = [.. (config.Accounts ?? []).Where(x => x != null)];
		foreach (var account in config.Accounts)
		{
			account.SteamId = account.SteamId?.Trim() ?? string.Empty;
			account.Permissions ??= new(false);
			if (!SteamSignIn.IsSteamId(account.SteamId))
			{
				Logger.Warn($"The account {account.Name} of the Control Panel can't sign in: its SteamId in config.webpanel.json has to be 17 digits that start with 7656119");
			}
		}
		config.Owner = config.Owner?.Trim() ?? string.Empty;
		LoadGroups();
		RefreshOwner();
		RefreshRights();
		LoadDevices();

		// Save the config in case we change the config structure
		SaveConfig();
		RestartServer();
	}

	/// <summary>Accounts had a password once. Saving the config drops them, so this is the only time anyone hears who they were.</summary>
	private static void WarnAboutOldAccounts(string text)
	{
		if (JsonConvert.DeserializeObject<JObject>(text)?["WebAccounts"] is not JArray { Count: > 0 } old)
		{
			return;
		}
		var names = old.OfType<JObject>().Select(x => x["Name"]?.ToString()).Where(x => !string.IsNullOrEmpty(x));
		Logger.Warn($"The Control Panel has no passwords anymore, everyone signs in with Steam. These accounts are gone from config.webpanel.json: {string.Join(", ", names)}. "
			+ "The owner can add them again with a Steam ID in the panel, under Accounts. c.webpanel.setowner makes a Steam ID the owner");
	}

	public static void SaveConfig()
	{
		File.WriteAllText(Defines.GetWebPanelConfigFile(), JsonConvert.SerializeObject(config ??= new(), Formatting.Indented));
	}

	public static void RestartServer()
	{
		server?.Shutdown();
		if (config.ShouldStartServer(out string reason))
		{
			BridgeServerInfo serverInfo = default;
			serverInfo.port = config.BridgeServer.Port;
			serverInfo.ip = config.BridgeServer.Ip;
			serverInfo.messages = serverMessages;
			serverInfo.context = nameof(WebControlPanel);
			serverInfo.maxConnections = config.BridgeServer.MaxConnections;
			serverInfo.maxConnectionsPerIp = config.BridgeServer.MaxConnectionsPerIp;
			serverInfo.relay = GetRelayKey();
			serverInfo.relayAddress = config.Relay.GetAddress();
			serverInfo.encryption = GetServerKey();
			if (serverInfo.encryption == null)
			{
				Logger.Warn("WebControlPanel couldn't start: Relay.Key in the config is damaged. Empty it to get a new one, which also changes the server's ID");
				return;
			}
			if (ownerAccount == null)
			{
				Logger.Warn("The Control Panel has no owner, who signs in with Steam and manages the accounts. Run c.webpanel.setowner with your Steam ID");
			}
			(server ??= new Server()).Start(serverInfo);
			if (Community.IsServerInitialized)
			{
				StartMapPicture();
			}
		}
		if (config.Enabled && !string.IsNullOrEmpty(reason))
		{
			Logger.Warn($"WebControlPanel couldn't start: {reason}");
		}
	}

	/// <summary>The port RCON listens on, or will once the server starts. 0 when RCON is off.</summary>
	private static int GetRconPort()
	{
		if (RCon.listenerNew != null)
		{
			return RCon.listenerNew.Port;
		}
		var password = Facepunch.CommandLine.GetSwitch("-rcon.password", Facepunch.CommandLine.GetSwitch("+rcon.password", string.Empty));
		if (!Community.Runtime.Config.Rcon || string.IsNullOrEmpty(password))
		{
			return 0;
		}
		return RCon.Port != 0 ? RCon.Port : ConVar.Server.port;
	}

	/// <summary>
	/// The key of this server for the relay, made the first time it's needed. Null when the relay is off or can't be used.
	/// </summary>
	public static BridgeRelayKey GetRelayKey()
	{
		if (!config.Relay.Enabled)
		{
			return null;
		}
		if (!Uri.TryCreate(config.Relay.GetAddress(), UriKind.Absolute, out var address) || address.Scheme is not ("ws" or "wss"))
		{
			Logger.Warn("WebControlPanel can't use the relay: its address in the config has to look like wss://relay.example.com, or be empty for Carbon's own");
			return null;
		}
		return GetServerKey();
	}

	private static BridgeRelayKey serverKey;
	private static string serverKeyText;

	/// <summary>
	/// The key this server proves itself with, through the relay and without it. Made the first time it's needed. Null when the one in the config is damaged.
	/// </summary>
	internal static BridgeRelayKey GetServerKey()
	{
		if (string.IsNullOrEmpty(config.Relay.Key))
		{
			config.Relay.Key = BridgeRelayKey.Create();
			SaveConfig();
		}
		if (serverKeyText == config.Relay.Key)
		{
			return serverKey;
		}
		try
		{
			serverKey = new BridgeRelayKey(config.Relay.Key);
		}
		catch (Exception)
		{
			serverKey = null;
		}
		serverKeyText = config.Relay.Key;
		return serverKey;
	}

	public partial class Config
	{
		/// <summary>Turns the web control panel on. It also needs a port or the relay.</summary>
		public bool Enabled = false;
		/// <summary>Steam ID of the owner, who can do everything and manages the accounts in the panel. Set it with c.webpanel.setowner.</summary>
		public string Owner = string.Empty;
		/// <summary>What the panel shows.</summary>
		public PanelConfig Panel = new();
		/// <summary>What happens around the camera of the 3D map, live.</summary>
		public LiveMapConfig LiveMap = new();
		/// <summary>Where the panel listens and how many can connect.</summary>
		public ServerConfig BridgeServer = new();
		/// <summary>Reaching the panel through a relay instead of a port.</summary>
		public RelayConfig Relay = new();
		/// <summary>Rights for several accounts at once. Easier to change in the panel, under Accounts.</summary>
		public Group[] Groups = [];
		/// <summary>Who can sign in besides the owner. Easier to change in the panel, under Accounts.</summary>
		public Account[] Accounts = [];
		/// <summary>Sites the panel can be on when someone signs in with Steam. One on your own computer always works.</summary>
		public string[] Pages = ["https://carbonmod.gg"];

		public bool ShouldStartServer(out string reason)
		{
			if (!Enabled)
			{
				reason = "The server is disabled in the config";
				return false;
			}

			if (BridgeServer.Port == 0 && Relay.Enabled)
			{
				reason = null;
				return true;
			}

			if (string.IsNullOrEmpty(BridgeServer.Ip))
			{
				reason = "The server IP isn't set in the config. Can just be set to 'localhost'";
				return false;
			}

			if (BridgeServer.Port == 0)
			{
				reason = "The server port isn't set in the config and the relay is off";
				return false;
			}

			if (BridgeServer.Port == GetRconPort())
			{
				reason = $"Port {BridgeServer.Port} is already used by WebRCON. Change the panel's with c.webpanel.setport, or WebRCON's with rcon.port";
				return false;
			}

			reason = null;
			return true;
		}
	}
}
