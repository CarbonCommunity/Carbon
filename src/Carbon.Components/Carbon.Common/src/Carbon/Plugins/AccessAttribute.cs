using JetBrains.Annotations;

namespace Carbon.Plugins;

/// <summary>Restricts a command to players <see cref="AccessControl"/> allows.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
[MeansImplicitUse]
public class AccessAttribute(string access) : CommandRuleAttribute
{
	public string Access { get; } = access;

	public override bool Allows(string playerId)
	{
		return AccessControl.Current.Allows(playerId, Access);
	}

	public override void Register(object owner)
	{
		AccessControl.Current.Register(Access, owner as BaseHookable);
	}
}
