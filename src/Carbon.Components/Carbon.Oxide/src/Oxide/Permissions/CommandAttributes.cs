using JetBrains.Annotations;

/// <summary>Restricts a command to players with the permission. Any one of them is enough when there are more.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
[MeansImplicitUse]
public class PermissionAttribute(string permission) : CommandRuleAttribute
{
	public string Name { get; } = permission;

	public override bool Allows(string playerId)
	{
		return Interface.Oxide.Permission.UserHasPermission(playerId, Name);
	}

	public override void Register(object owner)
	{
		if (owner is BaseHookable hookable && !Interface.Oxide.Permission.PermissionExists(Name, hookable))
		{
			Interface.Oxide.Permission.RegisterPermission(Name, hookable);
		}
	}
}

/// <summary>Restricts a command to members of the group. Any one of them is enough when there are more.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
[MeansImplicitUse]
public class GroupAttribute(string group) : CommandRuleAttribute
{
	public string Name { get; } = group;

	public override string DeniedPhrase => "no_group";

	public override bool Allows(string playerId)
	{
		return Interface.Oxide.Permission.UserHasGroup(playerId, Name);
	}
}
