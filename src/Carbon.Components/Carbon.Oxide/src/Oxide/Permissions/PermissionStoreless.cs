namespace Oxide.Core.Libraries;

/// <summary>
/// Permission backend that never persists anything.
/// </summary>
public class PermissionStoreless : Permission
{
	public override void SaveData()
	{

	}
	public override void LoadFromDatafile()
	{
		userdata = [];
		groupdata = [];

		var playerDefaultGroup = PermissionsConfig.Current.PlayerDefaultGroup;
		var adminDefaultGroup = PermissionsConfig.Current.AdminDefaultGroup;
		var moderatorDefaultGroup = PermissionsConfig.Current.ModeratorDefaultGroup;

		if (!string.IsNullOrEmpty(playerDefaultGroup) && !GroupExists(playerDefaultGroup))
			CreateGroup(playerDefaultGroup, playerDefaultGroup.ToCamelCase(), 0);
		if (!string.IsNullOrEmpty(adminDefaultGroup) && !GroupExists(adminDefaultGroup))
			CreateGroup(adminDefaultGroup, adminDefaultGroup.ToCamelCase(), 1);
		if (!string.IsNullOrEmpty(moderatorDefaultGroup) && !GroupExists(moderatorDefaultGroup))
			CreateGroup(moderatorDefaultGroup, moderatorDefaultGroup.ToCamelCase(), 1);

		IsLoaded = true;
	}
}
