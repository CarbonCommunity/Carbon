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
		config.Accounts = [.. (config.Accounts ?? []).Where(x => x != null)];
		foreach (var account in config.Accounts)
		{
			account.SteamId = account.SteamId?.Trim() ?? string.Empty;
			account.Permissions ??= new(false);
		}
		config.Owner = config.Owner?.Trim() ?? string.Empty;
		TakeOldAccounts(text);
		RefreshOwner();
		LoadDevices();

		// Save the config in case we change the config structure
		SaveConfig();
		RestartServer();
	}

	/// <summary>
	/// Accounts used to have a password, which goes away when the config gets saved. The names and rights stay, without anyone being able
	/// to use them until they have a Steam ID.
	/// </summary>
	private static void TakeOldAccounts(string text)
	{
		if (JObject.Parse(text)["WebAccounts"] is not JArray old)
		{
			return;
		}
		// The one Carbon made was the owner's, who gets everything anyway.
		var accounts = old.OfType<JObject>().Where(x => (string)x["Name"] != "owner").Select(x => new Account
		{
			Name = (string)x["Name"] ?? string.Empty,
			Permissions = x["Permissions"]?.ToObject<Permissions>() ?? new(false)
		}).ToArray();
		config.Accounts = [.. config.Accounts, .. accounts];
		Logger.Warn("The Control Panel has no passwords anymore, everyone signs in with Steam. The old ones were removed from config.webpanel.json"
			+ (accounts.Length > 0 ? $". Accounts that need a Steam ID before they work again: {string.Join(", ", accounts.Select(x => x.Name))}. The owner can add it in the panel under Accounts" : string.Empty));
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
			if (GetServerKey() == null)
			{
				Logger.Warn("WebControlPanel couldn't start: Relay.Key in the config is damaged. Empty it to get a new one, which also changes the server's ID");
				return;
			}
			if (ownerAccount == null)
			{
				Logger.Warn("The Control Panel has no owner, so nobody can sign in. Run c.webpanel.setowner with your Steam ID");
			}
			(server ??= new Server()).Start(serverInfo);
			if (Community.IsServerInitialized && !MAPINFO_CACHE.IsValid())
			{
				MAPINFO_CACHE = MapInfo.Get(config.Panel.MapImageScale);
			}
		}
		if (config.Enabled && !string.IsNullOrEmpty(reason))
		{
			Logger.Warn($"WebControlPanel couldn't start: {reason}");
		}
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

	public class Config
	{
		/// <summary>Turns the web control panel on. It also needs a port or the relay.</summary>
		public bool Enabled = false;
		/// <summary>Steam ID of the owner, who can do everything and manages the accounts in the panel. Nobody can sign in while it's empty.</summary>
		public string Owner = string.Empty;
		/// <summary>What the panel shows.</summary>
		public PanelConfig Panel = new();
		/// <summary>Where the panel listens and how many can connect.</summary>
		public ServerConfig BridgeServer = new();
		/// <summary>Reaching the panel through a relay instead of a port.</summary>
		public RelayConfig Relay = new();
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

			reason = null;
			return true;
		}
	}
}
