namespace Oxide.Game.Rust.Libraries;

/// <summary>Registers chat and console commands, optionally restricted to permissions and groups.</summary>
public class Command : CommandLibrary
{
	public void AddChatCommand(string command, BaseHookable plugin, Action<BasePlayer, string, string[]> callback, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false)
	{
		base.AddChatCommand(command, plugin, callback, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	public void AddChatCommand(string command, BaseHookable plugin, string method, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false)
	{
		base.AddChatCommand(command, plugin, method, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	public void AddChatCommand(string command, BaseHookable plugin, MethodInfo methodInfo, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false)
	{
		base.AddChatCommand(command, plugin, methodInfo, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	public void AddConsoleCommand(string command, BaseHookable plugin, Action<BasePlayer, string, string[]> callback, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false)
	{
		base.AddConsoleCommand(command, plugin, callback, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	public void AddConsoleCommand(string command, BaseHookable plugin, string method, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false)
	{
		base.AddConsoleCommand(command, plugin, method, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	public void AddConsoleCommand(string command, BaseHookable plugin, MethodInfo methodInfo, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false)
	{
		base.AddConsoleCommand(command, plugin, methodInfo, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	public void AddConsoleCommand(string command, BaseHookable plugin, Func<ConsoleSystem.Arg, bool> callback, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false)
	{
		base.AddConsoleCommand(command, plugin, callback, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	public void AddCommand(string command, BaseHookable plugin, string method, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = true, bool doCooldownPenalty = false)
	{
		base.AddCommand(command, plugin, method, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	public void AddCommand(string command, BaseHookable plugin, Action<BasePlayer, string, string[]> callback, string help = null, object reference = null, string[] permissions = null, string[] groups = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = true, bool doCooldownPenalty = false)
	{
		base.AddCommand(command, plugin, callback, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, GetRules(permissions, groups));
	}

	/// <summary>Turns permission and group names into command rules.</summary>
	public static CommandRuleAttribute[] GetRules(string[] permissions, string[] groups)
	{
		var rules = new List<CommandRuleAttribute>();

		if (permissions != null)
		{
			rules.AddRange(permissions.Where(x => !string.IsNullOrEmpty(x)).Select(x => new PermissionAttribute(x)));
		}

		if (groups != null)
		{
			rules.AddRange(groups.Where(x => !string.IsNullOrEmpty(x)).Select(x => new GroupAttribute(x)));
		}

		return rules.Count == 0 ? null : rules.ToArray();
	}
}
