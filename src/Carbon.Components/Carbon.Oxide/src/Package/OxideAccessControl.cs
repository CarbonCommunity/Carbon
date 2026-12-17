namespace Oxide.Compatibility;

/// <summary>Answers Carbon's access checks with the Oxide permission system.</summary>
public class OxideAccessControl : AccessControl
{
	private static Permission Permission => Interface.Oxide.Permission;

	public override bool Allows(string playerId, string access, bool adminByDefault = true)
	{
		EnsureUser(playerId);
		return Permission.UserHasPermission(playerId, access);
	}

	public override bool IsMember(string playerId, string group)
	{
		if (string.IsNullOrEmpty(group))
		{
			return false;
		}

		EnsureUser(playerId);
		return Permission.UserHasGroup(playerId, group);
	}

	public override void Register(string access, BaseHookable owner)
	{
		if (!Permission.PermissionExists(access, owner))
		{
			Permission.RegisterPermission(access, owner);
		}
	}

	public override void RegisterGroup(string group, string title)
	{
		if (!string.IsNullOrEmpty(group) && !Permission.GroupExists(group))
		{
			Permission.CreateGroup(group, title, 0);
		}
	}

	public override void Unregister(BaseHookable owner)
	{
		Permission.UnregisterPermissions(owner);
	}

	public override string[] GetRegistered(BaseHookable owner)
	{
		return Permission.GetPermissions(owner);
	}

	private static void EnsureUser(string playerId)
	{
		if (!Permission.UserIdValid(playerId) || Permission.UserExists(playerId))
		{
			return;
		}

		Permission.GetUserData(playerId, true);

		var config = PermissionsConfig.Current;

		if (config.AutoGrantPlayerGroup && !string.IsNullOrEmpty(config.PlayerDefaultGroup))
		{
			Permission.AddUserGroup(playerId, config.PlayerDefaultGroup);
		}
	}
}
