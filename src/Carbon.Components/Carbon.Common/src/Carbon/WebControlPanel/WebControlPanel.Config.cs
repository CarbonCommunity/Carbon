using Facepunch;
using Newtonsoft.Json;

namespace Carbon;

public static partial class WebControlPanel
{
	public static void LoadConfig()
	{
		var configFile = Defines.GetWebPanelConfigFile();
		if (!File.Exists(configFile))
		{
			SaveConfig();
			return;
		}
		config = JsonConvert.DeserializeObject<Config>(File.ReadAllText(configFile));

		// Save the config in case we change the config structure
		SaveConfig();
		RestartServer();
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
			if (serverInfo.relay != null && config.WebAccounts.Any(x => x.Password is not { Length: >= 12 }))
			{
				Logger.Warn("An account of the Control Panel has a password with less than 12 characters. With the relay on, anyone who knows the server's ID can try to guess it, so make it longer in config.webpanel.json");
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
		if (string.IsNullOrEmpty(config.Relay.Key))
		{
			config.Relay.Key = BridgeRelayKey.Create();
			SaveConfig();
		}
		try
		{
			return new BridgeRelayKey(config.Relay.Key);
		}
		catch (Exception)
		{
			Logger.Warn("WebControlPanel can't use the relay: its key in the config is damaged. Empty it to get a new one, which also changes the server's ID");
			return null;
		}
	}

	public class Config
	{
		/// <summary>Turns the web control panel on. It also needs a port or the relay.</summary>
		public bool Enabled = false;
		/// <summary>What the panel shows.</summary>
		public PanelConfig Panel = new();
		/// <summary>Where the panel listens and how many can connect.</summary>
		public ServerConfig BridgeServer = new();
		/// <summary>Reaching the panel through a relay instead of a port.</summary>
		public RelayConfig Relay = new();
		/// <summary>Who can connect. The password alone decides which account you get, so give each one its own.</summary>
		public Account[] WebAccounts = [new()
		{
			Name = "owner",
			Password = BridgeRelayKey.CreatePassword(),
			Permissions = new Permissions(true)
		}];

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
