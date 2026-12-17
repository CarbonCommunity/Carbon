namespace Oxide.Compatibility;

/// <summary>Metadata of the hooks the permission system calls, so they show up in hook listings.</summary>
public class PermissionHooks
{
	[HookAttribute.Patch("OnGroupCreated", "OnGroupCreated", typeof(Permission), nameof(Permission.CreateGroup))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when group got created.")]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Parameter("title", typeof(string))]
	[MetadataAttribute.Parameter("rank", typeof(int))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnGroupCreated : Patch;

	[HookAttribute.Patch("OnGroupDeleted", "OnGroupDeleted", typeof(Permission), nameof(Permission.RemoveGroup))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when group got obliterated.")]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnGroupDeleted : Patch;

	[HookAttribute.Patch("OnGroupParentSet", "OnGroupParentSet", typeof(Permission), nameof(Permission.SetGroupParent))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when group parent is set.")]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Parameter("parentGroup", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnGroupParentSet : Patch;

	[HookAttribute.Patch("OnGroupPermissionGranted", "OnGroupPermissionGranted", typeof(Permission), nameof(Permission.GrantGroupPermission))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when a permission has been assigned to a group.")]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Parameter("permission", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnGroupPermissionGranted : Patch;

	[HookAttribute.Patch("OnGroupPermissionRevoked", "OnGroupPermissionRevoked", typeof(Permission), nameof(Permission.RevokeGroupPermission))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when a permission has been revoked from a group.")]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Parameter("permission", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnGroupPermissionRevoked : Patch;

	[HookAttribute.Patch("OnGroupRankSet", "OnGroupRankSet", typeof(Permission), nameof(Permission.SetGroupRank))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when group rank is set.")]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Parameter("rank", typeof(int))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnGroupRankSet : Patch;

	[HookAttribute.Patch("OnGroupTitleSet", "OnGroupTitleSet", typeof(Permission), nameof(Permission.SetGroupTitle))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when group title is set.")]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Parameter("title", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnGroupTitleSet : Patch;

	[HookAttribute.Patch("OnPermissionRegistered", "OnPermissionRegistered", typeof(Permission), nameof(Permission.RegisterPermission))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when a permission has been registered for a plugin.")]
	[MetadataAttribute.Parameter("permission", typeof(string))]
	[MetadataAttribute.Parameter("plugin", typeof(Plugin))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnPermissionRegistered : Patch;

	[HookAttribute.Patch("OnPermissionsUnregistered", "OnPermissionsUnregistered", typeof(Permission), nameof(Permission.UnregisterPermissions))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when all permission of a plugin have been unregistered.")]
	[MetadataAttribute.Parameter("plugin", typeof(Plugin))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnPermissionsUnregistered : Patch;

	[HookAttribute.Patch("OnUserGroupAdded", "OnUserGroupAdded", typeof(Permission), nameof(Permission.AddUserGroup))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Whenever an user is added to a group.")]
	[MetadataAttribute.Parameter("playerId", typeof(string))]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnUserGroupAdded : Patch;

	[HookAttribute.Patch("OnUserGroupRemoved", "OnUserGroupRemoved", typeof(Permission), nameof(Permission.RemoveUserGroup))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Whenever an user is removed from a group.")]
	[MetadataAttribute.Parameter("playerId", typeof(string))]
	[MetadataAttribute.Parameter("group", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnUserGroupRemoved : Patch;

	[HookAttribute.Patch("OnUserNameUpdated", "OnUserNameUpdated", typeof(Permission), nameof(Permission.UpdateNickname))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called the nickname of a player gets updated.")]
	[MetadataAttribute.Parameter("id", typeof(string))]
	[MetadataAttribute.Parameter("oldName", typeof(string))]
	[MetadataAttribute.Parameter("newName", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnUserNameUpdated : Patch;

	[HookAttribute.Patch("OnUserPermissionGranted", "OnUserPermissionGranted", typeof(Permission), nameof(Permission.GrantUserPermission))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when a permission has been granted to a user.")]
	[MetadataAttribute.Parameter("playerId", typeof(string))]
	[MetadataAttribute.Parameter("permission", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnUserPermissionGranted : Patch;

	[HookAttribute.Patch("OnUserPermissionRevoked", "OnUserPermissionRevoked", typeof(Permission), nameof(Permission.RevokeUserPermission))]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Permissions")]
	[MetadataAttribute.Info("Gets called when a permission has been revoked from a user.")]
	[MetadataAttribute.Parameter("playerId", typeof(string))]
	[MetadataAttribute.Parameter("permission", typeof(string))]
	[MetadataAttribute.Assembly("Carbon.Oxide.dll")]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnUserPermissionRevoked : Patch;
}
