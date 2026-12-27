namespace Carbon.Components;

/// <summary>Decides who may use modules and the admin panel. Server owners only, unless replaced.</summary>
public class AccessControl
{
	/// <summary>The active implementation. Assign your own to plug in a permission system.</summary>
	public static AccessControl Current { get; set; } = new();

	/// <summary>Whether a player has the access. <paramref name="adminByDefault"/> tells if owners get it without a permission system.</summary>
	public virtual bool Allows(string playerId, string access, bool adminByDefault = true)
	{
		return adminByDefault && ulong.TryParse(playerId, out var id) && ServerUsers.Is(id, ServerUsers.UserGroup.Owner);
	}

	/// <summary>Whether a player belongs to a group.</summary>
	public virtual bool IsMember(string playerId, string group)
	{
		return false;
	}

	/// <summary>Announces an access name so it can be granted.</summary>
	public virtual void Register(string access, BaseHookable owner)
	{
	}

	/// <summary>Announces a group so players can be added to it.</summary>
	public virtual void RegisterGroup(string group, string title)
	{
	}

	/// <summary>Drops every access name the owner announced.</summary>
	public virtual void Unregister(BaseHookable owner)
	{
	}

	/// <summary>Access names the owner announced.</summary>
	public virtual string[] GetRegistered(BaseHookable owner)
	{
		return [];
	}
}
