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

	public static bool TryFindAccount(string password, out Account account)
	{
		if (string.IsNullOrEmpty(password))
		{
			account = null;
			return false;
		}
		return (account = FindAccount(password)) != null;
	}

	public static Account FindAccount(string password)
	{
		for (int i = 0; i < config.WebAccounts.Length; i++)
		{
			var account = config.WebAccounts[i];
			if (account.Password == password)
			{
				return account;
			}
		}
		return null;
	}

	public class Account
	{
		/// <summary>Name of the account. Not needed to connect.</summary>
		public string Name;
		/// <summary>Password to connect with. Use letters and digits only. The first account gets a random one.</summary>
		public string Password;
		/// <summary>What the account can see and do. Anything not listed is off.</summary>
		public Permissions Permissions = new(false);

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
