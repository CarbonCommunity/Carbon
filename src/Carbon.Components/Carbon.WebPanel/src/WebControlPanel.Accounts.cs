using Facepunch;
using Newtonsoft.Json;

namespace Carbon;

public static partial class WebControlPanel
{
	[WebCall]
	private static void RPC_AccountPermissions(BridgeRead read)
	{
		if (read.Connection.Reference is not Account { Rights: Permissions permissions })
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
		WriteGroups(write, all);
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
		// Without the ones it has from its groups, those come after all accounts.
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
		var isReplacing = read.Unread > 0 && read.Bool();
		var oldName = isReplacing ? read.String(60) : string.Empty;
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

		RefreshRights();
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
		if (server == null)
		{
			return;
		}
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
		account.Rights.Serialize(write);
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
			Rights = new(true),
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
		/// <summary>Names of the groups the account is in. It can do what they can.</summary>
		public string[] Groups = [];
		/// <summary>What the account can see and do besides what its groups can. Anything not listed is off.</summary>
		public Permissions Permissions = new(false);

		/// <summary>Everything the account may do, its groups included. This is what counts.</summary>
		[JsonIgnore]
		public Permissions Rights { get; internal set; } = new(false);

		[JsonIgnore]
		public bool IsOwner { get; internal set; }

		/// <summary>For Newtonsoft: the ones with a password have none.</summary>
		public bool ShouldSerializeSteamId()
		{
			return this is not PasswordAccount;
		}

		public bool ShouldSerializeGroups()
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
				PermissionTypes.ConsoleView => account.Rights.console_view,
				PermissionTypes.ConsoleInput => account.Rights.console_input,
				PermissionTypes.ChatView => account.Rights.chat_view,
				PermissionTypes.ChatInput => account.Rights.chat_input,
				PermissionTypes.PlayersView => account.Rights.players_view,
				PermissionTypes.PlayersIp => account.Rights.players_ip,
				PermissionTypes.PlayersInventory => account.Rights.players_inventory,
				PermissionTypes.EntitiesView => account.Rights.entities_view,
				PermissionTypes.EntitiesEdit => account.Rights.entities_edit,
				PermissionTypes.PermissionsView => account.Rights.permissions_view,
				PermissionTypes.PermissionsEdit => account.Rights.permissions_edit,
				PermissionTypes.ProfilerView => account.Rights.profiler_view,
				PermissionTypes.ProfilerLoad => account.Rights.profiler_load,
				PermissionTypes.ProfilerEdit => account.Rights.profiler_edit,
				PermissionTypes.PluginsView => account.Rights.plugins_view,
				PermissionTypes.PluginsEdit => account.Rights.plugins_edit,
				PermissionTypes.MapView => account.Rights.map_view,
				PermissionTypes.MapEntities => account.Rights.map_entities,
				PermissionTypes.MapTerrain => account.Rights.map_terrain,
				PermissionTypes.MapData => account.Rights.map_data,
				PermissionTypes.DrawUi => account.Rights.draw_ui,
				PermissionTypes.ContentView => account.Rights.content_view,
				PermissionTypes.ContentEdit => account.Rights.content_edit,
				PermissionTypes.FilesView => account.Rights.files_view,
				PermissionTypes.FilesEdit => account.Rights.files_edit,
				PermissionTypes.MapReports => account.Rights.map_reports,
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
		/// <summary>Read the files of the server, with the passwords and keys in them.</summary>
		public bool files_view = enabled;
		/// <summary>Change, make, move and delete files of the server. Needs files_view.</summary>
		public bool files_edit = enabled;
		/// <summary>See what players reported on the map, and mark it as done.</summary>
		public bool map_reports = enabled;

		/// <summary>How many <see cref="Serialize"/> writes.</summary>
		internal const int Count = 26;

		internal void Add(Permissions other)
		{
			console_view |= other.console_view;
			console_input |= other.console_input;
			chat_view |= other.chat_view;
			chat_input |= other.chat_input;
			players_view |= other.players_view;
			players_ip |= other.players_ip;
			players_inventory |= other.players_inventory;
			entities_view |= other.entities_view;
			entities_edit |= other.entities_edit;
			permissions_view |= other.permissions_view;
			permissions_edit |= other.permissions_edit;
			profiler_view |= other.profiler_view;
			profiler_load |= other.profiler_load;
			profiler_edit |= other.profiler_edit;
			plugins_view |= other.plugins_view;
			plugins_edit |= other.plugins_edit;
			map_view |= other.map_view;
			map_entities |= other.map_entities;
			map_terrain |= other.map_terrain;
			map_data |= other.map_data;
			draw_ui |= other.draw_ui;
			content_view |= other.content_view;
			content_edit |= other.content_edit;
			files_view |= other.files_view;
			files_edit |= other.files_edit;
			map_reports |= other.map_reports;
		}

		internal bool IsSame(Permissions other)
		{
			return console_view == other.console_view
				&& console_input == other.console_input
				&& chat_view == other.chat_view
				&& chat_input == other.chat_input
				&& players_view == other.players_view
				&& players_ip == other.players_ip
				&& players_inventory == other.players_inventory
				&& entities_view == other.entities_view
				&& entities_edit == other.entities_edit
				&& permissions_view == other.permissions_view
				&& permissions_edit == other.permissions_edit
				&& profiler_view == other.profiler_view
				&& profiler_load == other.profiler_load
				&& profiler_edit == other.profiler_edit
				&& plugins_view == other.plugins_view
				&& plugins_edit == other.plugins_edit
				&& map_view == other.map_view
				&& map_entities == other.map_entities
				&& map_terrain == other.map_terrain
				&& map_data == other.map_data
				&& draw_ui == other.draw_ui
				&& content_view == other.content_view
				&& content_edit == other.content_edit
				&& files_view == other.files_view
				&& files_edit == other.files_edit
				&& map_reports == other.map_reports;
		}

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
			write.WriteObject(files_view);
			write.WriteObject(files_edit);
			write.WriteObject(map_reports);
		}

		/// <summary>Reads how many there are and then each one. What a panel doesn't know yet stays off.</summary>
		internal static Permissions Deserialize(BridgeRead read)
		{
			var left = read.Int32();
			var permissions = new Permissions(false)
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
				content_edit = Next(),
				files_view = Next(),
				files_edit = Next(),
				map_reports = Next()
			};
			// A newer panel can know more. Whatever comes after them has to be read from the right place.
			for (left = Math.Min(left, 1000); left > 0;)
			{
				Next();
			}
			return permissions;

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
		ContentEdit,
		FilesView,
		FilesEdit,
		MapReports
	}
}
