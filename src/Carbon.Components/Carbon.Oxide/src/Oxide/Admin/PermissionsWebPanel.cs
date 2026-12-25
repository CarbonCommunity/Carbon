using Facepunch;
using static Carbon.WebControlPanel;

namespace Oxide.Compatibility;

/// <summary>Web control panel calls managing permissions.</summary>
public static class PermissionsWebPanel
{
	private const int MaxFoundUsers = 1000;

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PermissionsView)]
	private static void RPC_GetPermissionsMetadata(BridgeRead read)
	{
		if (Community.Runtime == null || Interface.Oxide.Permission == null)
		{
			return;
		}

		var permission = Interface.Oxide.Permission;

		using var plugins = Pool.Get<PooledList<HookableInfo>>();
		using var modules = Pool.Get<PooledList<HookableInfo>>();

		foreach (var package in ModLoader.Packages)
		{
			if (package.IsCoreMod)
			{
				continue;
			}

			foreach (var plugin in package.Plugins)
			{
				var permissions = permission.GetPermissions(plugin);

				if (permissions == null || permissions.Length == 0)
				{
					continue;
				}

				plugins.Add(HookableInfo.Get(plugin, permissions));
			}
		}
		foreach (var module in Community.Runtime.Modules.All)
		{
			var permissions = permission.GetPermissions(module);

			if (permissions == null || permissions.Length == 0)
			{
				continue;
			}

			modules.Add(HookableInfo.Get(module, permissions));
		}

		var write = StartRpcResponse();
		var groups = permission.GetGroups();
		var allPermissions = permission.GetPermissions();

		write.WriteObject(groups.Length);
		for (int i = 0; i < groups.Length; i++)
		{
			write.WriteObject(groups[i]);
		}
		write.WriteObject(allPermissions.Length);
		for (int i = 0; i < allPermissions.Length; i++)
		{
			write.WriteObject(allPermissions[i]);
		}
		write.WriteObject(plugins.Count);
		for (int i = 0; i < plugins.Count; i++)
		{
			plugins[i].Serialize(write);
		}
		write.WriteObject(modules.Count);
		for (int i = 0; i < modules.Count; i++)
		{
			modules[i].Serialize(write);
		}
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PermissionsView)]
	private static void RPC_GetGroupPermissions(BridgeRead read)
	{
		var group = read.String();
		var permissions = Interface.Oxide.Permission.GetGroupPermissions(group, true);
		var write = StartRpcResponse();
		write.WriteObject(permissions.Length);
		for (int i = 0; i < permissions.Length; i++)
		{
			write.WriteObject(permissions[i]);
		}
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PermissionsEdit)]
	private static void RPC_TogglePermission(BridgeRead read)
	{
		var group = read.String();
		var permission = read.String();
		var plugin = read.String();
		var hookable = ModLoader.FindPlugin(plugin) ?? Community.Runtime.Modules.All.FirstOrDefault(x => x.Name.Equals(plugin));

		switch (permission)
		{
			case "grantall":
				foreach (var perm in Interface.Oxide.Permission.GetPermissions(hookable))
				{
					Interface.Oxide.Permission.GrantGroupPermission(group, perm, null);
				}
				return;
			case "revokeall":
				foreach (var perm in Interface.Oxide.Permission.GetPermissions(hookable))
				{
					Interface.Oxide.Permission.RevokeGroupPermission(group, perm);
				}
				return;
		}

		if (Interface.Oxide.Permission.GroupHasPermission(group, permission))
		{
			Interface.Oxide.Permission.RevokeGroupPermission(group, permission);
		}
		else
		{
			Interface.Oxide.Permission.GrantGroupPermission(group, permission, null);
		}
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PermissionsView)]
	private static void RPC_GetUserMetadata(BridgeRead read)
	{
		var steamId = read.String();
		var permission = Interface.Oxide.Permission;

		var user = permission.FindUser(steamId);
		if (user.Value == null)
		{
			return;
		}

		var write = StartRpcResponse();
		UserInfo.Get(user.Key, user.Value, true).Serialize(write);
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PermissionsView)]
	private static void RPC_SearchUsers(BridgeRead read)
	{
		var search = read.String();

		var permission = Interface.Oxide.Permission;
		using var users = Pool.Get<PooledList<UserInfo>>();
		foreach (var user in permission.userdata)
		{
			if (user.Value == null)
			{
				continue;
			}
			if (search == user.Key || (user.Value.LastSeenNickname ?? string.Empty).IndexOf(search, System.StringComparison.OrdinalIgnoreCase) >= 0)
			{
				users.Add(UserInfo.Get(user.Key, user.Value));
			}
			if (users.Count >= MaxFoundUsers)
			{
				break;
			}
		}

		var write = StartRpcResponse();
		write.WriteObject(users.Count);
		for (int i = 0; i < users.Count; i++)
		{
			users[i].Serialize(write);
		}
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PermissionsEdit)]
	private static void RPC_ToggleUserGroup(BridgeRead read)
	{
		var steamId = read.String();
		var group = read.String();

		var permission = Interface.Oxide.Permission;
		var user = permission.FindUser(steamId);
		if (user.Value == null)
		{
			return;
		}

		if (user.Value.Groups.Contains(group))
		{
			permission.RemoveUserGroup(user.Key, group);
		}
		else
		{
			permission.AddUserGroup(user.Key, group);
		}
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PermissionsEdit)]
	private static void RPC_ToggleUserPermission(BridgeRead read)
	{
		var steamId = read.String();
		var permissionName = read.String();

		var permission = Interface.Oxide.Permission;
		var user = permission.FindUser(steamId);
		if (user.Value == null)
		{
			return;
		}

		if (user.Value.Perms.Contains(permissionName))
		{
			permission.RevokeUserPermission(user.Key, permissionName);
		}
		else
		{
			permission.GrantUserPermission(user.Key, permissionName, null);
		}
	}

	public struct HookableInfo
	{
		private string name;
		private string author;
		private string[] permissions;

		public static HookableInfo Get(BaseHookable hookable, string[] permissions)
		{
			HookableInfo info = default;
			info.name = hookable.Name;
			if (hookable is Plugin rustPlugin)
			{
				info.author = rustPlugin.Author;
			}
			info.permissions = permissions;
			return info;
		}

		public void Serialize(BridgeWrite write)
		{
			write.WriteObject(name);
			write.WriteObject(author);
			if (permissions == null)
			{
				write.WriteObject(0);
			}
			else
			{
				write.WriteObject(permissions.Length);
				for (int i = 0; i < permissions.Length; i++)
				{
					write.WriteObject(permissions[i]);
				}
			}
		}
	}

	public struct UserInfo
	{
		private string displayName;
		private string steamId;
		private UserData data;
		private bool permissionsOnly;

		public static UserInfo Get(string steamId, UserData user, bool permissionsOnly = false)
		{
			UserInfo info = default;
			info.displayName = user.LastSeenNickname;
			info.steamId = steamId;
			info.data = user;
			info.permissionsOnly = permissionsOnly;
			return info;
		}

		public void Serialize(BridgeWrite write)
		{
			if (permissionsOnly)
			{
				write.WriteObject(steamId);
				write.WriteObject(data.Perms.Count);
				foreach (var perm in data.Perms)
				{
					write.WriteObject(perm);
				}
				write.WriteObject(data.Groups.Count);
				foreach (var group in data.Groups)
				{
					write.WriteObject(group);
				}
			}
			else
			{
				write.WriteObject(displayName);
				write.WriteObject(steamId);
			}
		}
	}
}
