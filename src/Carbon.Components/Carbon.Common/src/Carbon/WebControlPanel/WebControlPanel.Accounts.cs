using Facepunch;
using Newtonsoft.Json;

namespace Carbon;

public static partial class WebControlPanel
{
	[WebCall]
	private static void RPC_AccountPermissions(BridgeRead read)
	{
		if (read.Connection.Reference is not Account { Permissions: Permissions permissions })
		{
			return;
		}
		var write = StartRpcResponse();
		permissions.Serialize(write);
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Everyone who can sign in, the owner first. Only for the owner.</summary>
	[WebCall]
	[WebCall.Condition.Owner]
	private static void RPC_Accounts(BridgeRead read)
	{
		var write = StartRpcResponse();
		Account[] all = [ownerAccount, .. config.Accounts.Where(x => SteamSignIn.IsSteamId(x.SteamId)), .. config.WebAccounts];
		write.WriteObject(all.Length);
		for (int i = 0; i < all.Length; i++)
		{
			WriteAccount(write, all[i]);
		}
		SendRpcResponse(read.Connection, write);
	}

	private static void WriteAccount(BridgeWrite write, Account account)
	{
		var known = devices.TryGetValue(account.SteamId ?? string.Empty, out var signedIn) ? signedIn.Where(x => !IsExpired(x)).ToArray() : [];
		write.WriteObject(account.SteamId ?? string.Empty);
		write.WriteObject(account.Name ?? string.Empty);
		write.WriteObject(account.IsOwner);
		write.WriteObject(IsAccountConnected(account));
		write.WriteObject(known.Length);
		for (int i = 0; i < known.Length; i++)
		{
			write.WriteObject(known[i].Name ?? string.Empty);
			write.WriteObject(known[i].LastUsed);
		}
		write.WriteObject(Permissions.Count);
		account.Permissions.Serialize(write);
	}

	/// <summary>Adds an account or changes the one with this Steam ID. Answers with what is wrong, or nothing.</summary>
	[WebCall]
	[WebCall.Condition.Owner]
	private static void RPC_SaveAccount(BridgeRead read)
	{
		var steamId = read.String().Trim();
		var name = read.String(60).Trim();
		var permissions = Permissions.Deserialize(read);
		// An account with a password that this one takes the place of.
		var isReplacing = read.Bool();
		var oldName = read.String(60);
		if (!SteamSignIn.IsSteamId(steamId))
		{
			RpcResponse(read, "That isn't a Steam ID. It has 17 digits and starts with 7656119.");
			return;
		}
		if (steamId == ownerAccount.SteamId)
		{
			RpcResponse(read, "That's the owner, who can do everything already.");
			return;
		}
		if (name.Length == 0)
		{
			name = steamId;
		}

		var account = FindAccount(steamId);
		if (account == null)
		{
			account = new();
			config.Accounts = [.. config.Accounts, account];
		}
		account.SteamId = steamId;
		account.Name = name;
		account.Permissions = permissions;
		SaveConfig();
		Logger.Log($"{ownerAccount.Name} saved the Control Panel account of {name} [{steamId}]");

		SendPermissions(account);
		if (isReplacing && FindPasswordAccountByName(oldName) is { } old)
		{
			RemovePasswordAccount(old);
			Logger.Log($"The password of {oldName} doesn't work anymore, {name} [{steamId}] signs in with Steam");
		}
		RpcResponse(read, string.Empty);
	}

	[WebCall]
	[WebCall.Condition.Owner]
	private static void RPC_RemoveAccount(BridgeRead read)
	{
		var steamId = read.String().Trim();
		var name = read.String(60);
		if (steamId.Length == 0 && FindPasswordAccountByName(name) is { } old)
		{
			RemovePasswordAccount(old);
			Logger.Log($"{ownerAccount.Name} removed the Control Panel account of {name}, which had a password");
			RpcResponse(read, string.Empty);
			return;
		}
		var account = Array.Find(config.Accounts, x => x.SteamId == steamId);
		if (account == null)
		{
			RpcResponse(read, "This account is gone already.");
			return;
		}
		config.Accounts = [.. config.Accounts.Where(x => x != account)];
		SaveConfig();
		SignOutEverywhere(account);
		Logger.Log($"{ownerAccount.Name} removed the Control Panel account of {account.Name} [{account.SteamId}]");
		RpcResponse(read, string.Empty);
	}

	/// <summary>Forgets every browser of an account, so all of them have to go through Steam again.</summary>
	[WebCall]
	[WebCall.Condition.Owner]
	private static void RPC_SignOutAccount(BridgeRead read)
	{
		if (FindAccount(read.String().Trim()) is not { } account)
		{
			RpcResponse(read, "This account is gone already.");
			return;
		}
		RpcResponse(read, string.Empty);
		SignOutEverywhere(account);
	}

	private static void SignOutEverywhere(Account account)
	{
		if (devices.Remove(account.SteamId ?? string.Empty))
		{
			SaveDevices();
		}
		CloseConnections(x => x.Reference == account);
	}

	private static bool IsAccountConnected(Account account)
	{
		for (int i = 0; i < server.ConnectionsList.Count; i++)
		{
			if (server.ConnectionsList[i].Reference == account)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>Tells the open panels of an account what it may do from now on.</summary>
	private static void SendPermissions(Account account)
	{
		using var connections = Pool.Get<PooledList<BridgeConnection>>();
		for (int i = 0; i < server.ConnectionsList.Count; i++)
		{
			if (server.ConnectionsList[i].Reference == account)
			{
				connections.Add(server.ConnectionsList[i]);
			}
		}
		if (connections.Count == 0)
		{
			return;
		}
		var write = StartRpcResponse(nameof(RPC_AccountPermissions));
		account.Permissions.Serialize(write);
		SendRpcResponse(connections, write);
	}

	/// <summary>Who can do everything and manage the accounts. Null until the server console named someone.</summary>
	private static Account ownerAccount;

	/// <summary>Makes someone the owner. The one before is out, unless there is an account for them too.</summary>
	public static void SetOwner(string steamId)
	{
		var before = ownerAccount;
		config.Owner = steamId;
		SaveConfig();
		RefreshOwner();
		if (before != null && before.SteamId != steamId)
		{
			SignOutEverywhere(before);
		}
		// Whoever had an account of their own comes back as the owner.
		CloseConnections(x => x.Reference is Account { IsOwner: false } account && account.SteamId == steamId);
	}

	private static void RefreshOwner()
	{
		ownerAccount = SteamSignIn.IsSteamId(config.Owner) ? new()
		{
			SteamId = config.Owner,
			Name = config.Accounts.FirstOrDefault(x => x.SteamId == config.Owner)?.Name ?? "Owner",
			Permissions = new(true),
			IsOwner = true
		} : null;
	}

	public static Account FindAccount(string steamId)
	{
		if (!SteamSignIn.IsSteamId(steamId))
		{
			return null;
		}
		return ownerAccount?.SteamId == steamId ? ownerAccount : Array.Find(config.Accounts, x => x.SteamId == steamId);
	}

	public class Account
	{
		/// <summary>Steam ID of the person, 17 digits. They prove it by signing in with Steam.</summary>
		public string SteamId = string.Empty;
		/// <summary>Name of the account, for you to know who it is.</summary>
		public string Name = string.Empty;
		/// <summary>What the account can see and do. Anything not listed is off.</summary>
		public Permissions Permissions = new(false);

		[JsonIgnore]
		public bool IsOwner { get; internal set; }

		/// <summary>For Newtonsoft: the ones with a password have none.</summary>
		public bool ShouldSerializeSteamId()
		{
			return this is not PasswordAccount;
		}

		public static bool HasPermission(BridgeConnection connection, PermissionTypes permission)
		{
			if (connection.Reference is not Account account)
			{
				return false;
			}
			return permission switch
			{
				PermissionTypes.ConsoleView => account.Permissions.console_view,
				PermissionTypes.ConsoleInput => account.Permissions.console_input,
				PermissionTypes.ChatView => account.Permissions.chat_view,
				PermissionTypes.ChatInput => account.Permissions.chat_input,
				PermissionTypes.PlayersView => account.Permissions.players_view,
				PermissionTypes.PlayersIp => account.Permissions.players_ip,
				PermissionTypes.PlayersInventory => account.Permissions.players_inventory,
				PermissionTypes.EntitiesView => account.Permissions.entities_view,
				PermissionTypes.EntitiesEdit => account.Permissions.entities_edit,
				PermissionTypes.PermissionsView => account.Permissions.permissions_view,
				PermissionTypes.PermissionsEdit => account.Permissions.permissions_edit,
				PermissionTypes.ProfilerView => account.Permissions.profiler_view,
				PermissionTypes.ProfilerLoad => account.Permissions.profiler_load,
				PermissionTypes.ProfilerEdit => account.Permissions.profiler_edit,
				PermissionTypes.PluginsView => account.Permissions.plugins_view,
				PermissionTypes.PluginsEdit => account.Permissions.plugins_edit,
				PermissionTypes.MapView => account.Permissions.map_view,
				PermissionTypes.MapEntities => account.Permissions.map_entities,
				PermissionTypes.MapTerrain => account.Permissions.map_terrain,
				PermissionTypes.MapData => account.Permissions.map_data,
				PermissionTypes.DrawUi => account.Permissions.draw_ui,
				PermissionTypes.ContentView => account.Permissions.content_view,
				PermissionTypes.ContentEdit => account.Permissions.content_edit,
				_ => false
			};
		}
	}

	public class Permissions(bool enabled)
	{
		/// <summary>Read the server console.</summary>
		public bool console_view = enabled;
		/// <summary>Run any server console command.</summary>
		public bool console_input = enabled;
		/// <summary>Read the chat.</summary>
		public bool chat_view = enabled;
		/// <summary>Send chat messages.</summary>
		public bool chat_input = enabled;
		/// <summary>See players, teams and clans.</summary>
		public bool players_view = enabled;
		/// <summary>See the IP addresses of players.</summary>
		public bool players_ip = enabled;
		/// <summary>See and move the items of players.</summary>
		public bool players_inventory = enabled;
		/// <summary>Search entities and see their details.</summary>
		public bool entities_view = enabled;
		/// <summary>Change and destroy entities.</summary>
		public bool entities_edit = enabled;
		/// <summary>See groups, users and their permissions.</summary>
		public bool permissions_view = enabled;
		/// <summary>Change groups, users and their permissions.</summary>
		public bool permissions_edit = enabled;
		/// <summary>See the profiler's state and saved profiles.</summary>
		public bool profiler_view = enabled;
		/// <summary>Open saved profiles.</summary>
		public bool profiler_load = enabled;
		/// <summary>Start and stop the profiler and delete profiles.</summary>
		public bool profiler_edit = enabled;
		/// <summary>See plugins and their details.</summary>
		public bool plugins_view = enabled;
		/// <summary>Load and unload plugins.</summary>
		public bool plugins_edit = enabled;
		/// <summary>See the map.</summary>
		public bool map_view = enabled;
		/// <summary>See entities on the map. Players also need players_view.</summary>
		public bool map_entities = enabled;
		/// <summary>Load the terrain of the map.</summary>
		public bool map_terrain = enabled;
		/// <summary>Load the prefabs of the map.</summary>
		public bool map_data = enabled;
		/// <summary>Show and remove UI on the screens of players.</summary>
		public bool draw_ui = enabled;
		/// <summary>See what players painted, photographed, recorded and wrote.</summary>
		public bool content_view = enabled;
		/// <summary>Remove what players painted, photographed, recorded and wrote.</summary>
		public bool content_edit = enabled;

		/// <summary>How many <see cref="Serialize"/> writes.</summary>
		internal const int Count = 23;

		public void Serialize(BridgeWrite write)
		{
			write.WriteObject(console_view);
			write.WriteObject(console_input);
			write.WriteObject(chat_view);
			write.WriteObject(chat_input);
			write.WriteObject(players_view);
			write.WriteObject(players_ip);
			write.WriteObject(players_inventory);
			write.WriteObject(entities_view);
			write.WriteObject(entities_edit);
			write.WriteObject(permissions_view);
			write.WriteObject(permissions_edit);
			write.WriteObject(profiler_view);
			write.WriteObject(profiler_load);
			write.WriteObject(profiler_edit);
			write.WriteObject(plugins_view);
			write.WriteObject(plugins_edit);
			write.WriteObject(map_view);
			write.WriteObject(map_entities);
			write.WriteObject(map_terrain);
			write.WriteObject(map_data);
			write.WriteObject(draw_ui);
			// The panel reads these in order: new ones go last
			write.WriteObject(content_view);
			write.WriteObject(content_edit);
		}

		/// <summary>Reads how many there are and then each one. What a panel doesn't know yet stays off.</summary>
		internal static Permissions Deserialize(BridgeRead read)
		{
			var left = read.Int32();
			return new(false)
			{
				console_view = Next(),
				console_input = Next(),
				chat_view = Next(),
				chat_input = Next(),
				players_view = Next(),
				players_ip = Next(),
				players_inventory = Next(),
				entities_view = Next(),
				entities_edit = Next(),
				permissions_view = Next(),
				permissions_edit = Next(),
				profiler_view = Next(),
				profiler_load = Next(),
				profiler_edit = Next(),
				plugins_view = Next(),
				plugins_edit = Next(),
				map_view = Next(),
				map_entities = Next(),
				map_terrain = Next(),
				map_data = Next(),
				draw_ui = Next(),
				content_view = Next(),
				content_edit = Next()
			};

			bool Next()
			{
				return left-- > 0 && read.Bool();
			}
		}
	}

	public enum PermissionTypes
	{
		None,
		ConsoleView,
		ConsoleInput,
		ChatView,
		ChatInput,
		PlayersView,
		PlayersIp,
		PlayersInventory,
		EntitiesView,
		EntitiesEdit,
		PermissionsView,
		PermissionsEdit,
		ProfilerView,
		ProfilerLoad,
		ProfilerEdit,
		PluginsView,
		PluginsEdit,
		MapView,
		MapEntities,
		MapTerrain,
		MapData,
		DrawUi,
		ContentView,
		ContentEdit
	}
}
