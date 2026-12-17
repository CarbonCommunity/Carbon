namespace Oxide.Plugins;

/// <summary>
/// Oxide's Rust plugin base: the Rust libraries, chat and console printing.
/// </summary>
public class RustPlugin : CSharpPlugin
{
	public Server server;
	public Oxide.Core.Libraries.Plugins plugins;
	public OxideMod mod;
	public Oxide.Game.Rust.Libraries.Rust rust;
	public Covalence covalence;

	public PluginManager Manager { get; set; }

	public Player Player => rust.Player;
	public Server Server => rust.Server;

	public override void Setup(string name, string author, Carbon.VersionNumber version, string description)
	{
		base.Setup(name, author, version, description);

		Manager = Interface.Oxide.RootPluginManager ?? new PluginManager();
		server = new Server();
		plugins = new Oxide.Core.Libraries.Plugins(Manager);
		mod = Interface.Oxide;
		rust = new Oxide.Game.Rust.Libraries.Rust();
		covalence = new Covalence();
	}

	internal OnlinePlayersField[] OnlinePlayers { get; private set; }

	public override void ILoadConfig()
	{
		OnlinePlayers = OnlinePlayersField.Find(this);

		foreach (var field in OnlinePlayers)
		{
			foreach (var player in BasePlayer.activePlayerList)
			{
				field.Add(player);
			}
		}

		base.ILoadConfig();
	}

	public virtual void HandleAddedToManager(PluginManager manager) { }
	public virtual void HandleRemovedFromManager(PluginManager manager) { }

	public static T GetLibrary<T>(string name = null) where T : class
	{
		return Interface.Oxide.GetLibrary<T>(name);
	}

	#region Printing

	private static string Format(string format, object[] args) => args == null || args.Length == 0 ? format : string.Format(format, args);

	private static long ChatId =>
#if MINIMAL
		0;
#else
		Community.Runtime.Core.DefaultServerChatId;
#endif

	protected void PrintToConsole(BasePlayer player, string format, params object[] args)
	{
		if (player == null || player.net == null)
		{
			return;
		}

		player.SendConsoleCommand("echo " + Format(format, args));
	}

	protected void PrintToConsole(string format, params object[] args)
	{
		if (BasePlayer.activePlayerList.Count >= 1)
		{
			ConsoleNetwork.BroadcastToAllClients("echo " + Format(format, args));
		}
	}

	protected void PrintToChat(BasePlayer player, string format, params object[] args)
	{
		PrintToChat(player, format, ChatId, args);
	}

	protected void PrintToChat(string format, params object[] args)
	{
		PrintToChat(format, ChatId, args);
	}

	protected void PrintToChat(BasePlayer player, string format, long chatId, params object[] args)
	{
		if (player == null || player.net == null)
		{
			return;
		}

		player.SendConsoleCommand("chat.add", 2, chatId, Format(format, args));
	}

	protected void PrintToChat(string format, long chatId, params object[] args)
	{
		if (BasePlayer.activePlayerList.Count > 0)
		{
			ConsoleNetwork.BroadcastToAllClients("chat.add", 2, chatId, Format(format, args));
		}
	}

	/// <summary>Replies to whoever ran a console command: the player's console, or the server log.</summary>
	protected void SendReply(ConsoleSystem.Arg arg, string format, params object[] args)
	{
		var basePlayer = arg?.Connection?.player as BasePlayer;

		if (basePlayer != null && basePlayer.net != null)
		{
			basePlayer.SendConsoleCommand($"echo {Format(format, args)}");
			return;
		}

		Puts(format, args);
	}

	protected void SendReply(BasePlayer player, string format, params object[] args)
	{
		PrintToChat(player, format, args);
	}

	protected void SendWarning(ConsoleSystem.Arg arg, string format, params object[] args)
	{
		var basePlayer = arg?.Connection?.player as BasePlayer;

		if (basePlayer != null && basePlayer.net != null)
		{
			basePlayer.SendConsoleCommand($"echo {Format(format, args)}");
			return;
		}

		PrintWarning(format, args);
	}

	protected void SendError(ConsoleSystem.Arg arg, string format, params object[] args)
	{
		var basePlayer = arg?.Connection?.player as BasePlayer;

		if (basePlayer != null && basePlayer.net != null)
		{
			basePlayer.SendConsoleCommand($"echo {Format(format, args)}");
			return;
		}

		PrintError(format, args);
	}

	#endregion

	protected void ForcePlayerPosition(BasePlayer player, Vector3 destination)
	{
		player.MovePosition(destination);

		if (!player.IsSpectating() || Vector3.Distance(player.transform.position, destination) > 25.0)
		{
			player.ClientRPC(RpcTarget.Player("ForcePositionTo", player), destination);
			return;
		}

		player.SendNetworkUpdate(BasePlayer.NetworkQueue.UpdateDistance);
	}
}
