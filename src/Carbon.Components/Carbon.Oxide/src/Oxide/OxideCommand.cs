using Carbon.Commands;

public class OxideCommand : AuthenticatedCommand
{
	public string Command { get { return Name; } set { Name = value; } }
	public BaseHookable Plugin { get; set; }
	public new Action<BasePlayer, string, string[]> Callback { get; set; }
	public string[] Permissions { get { return GetNames<PermissionAttribute>(x => x.Name); } set { SetRules<PermissionAttribute>(Oxide.Game.Rust.Libraries.Command.GetRules(value, null)); } }
	public string[] Groups { get { return GetNames<GroupAttribute>(x => x.Name); } set { SetRules<GroupAttribute>(Oxide.Game.Rust.Libraries.Command.GetRules(null, value)); } }
	public int AuthLevel { get { return Auth == null ? default : Auth.AuthLevel; } set { if (Auth != null) Auth.AuthLevel = value; } }
	public int Cooldown { get { return Auth == null ? default : Auth.Cooldown; } set { if (Auth != null) Auth.Cooldown = value; } }
	public bool DoCooldownPenalty { get { return Auth == null ? default : Auth.DoCooldownPenalty; } set { if (Auth != null) Auth.DoCooldownPenalty = value; } }
	public bool IsHidden { get { return HasFlag(CommandFlags.Hidden); } set { SetFlag(CommandFlags.Hidden, value); } }
	public bool Protected { get { return HasFlag(CommandFlags.Protected); } set { SetFlag(CommandFlags.Protected, value); } }

	private string[] GetNames<T>(Func<T, string> name) where T : CommandRuleAttribute
	{
		return Auth?.Rules?.OfType<T>().Select(name).ToArray();
	}

	private void SetRules<T>(CommandRuleAttribute[] rules) where T : CommandRuleAttribute
	{
		if (Auth != null)
		{
			Auth.Rules = [.. (Auth.Rules ?? []).Where(x => x is not T), .. rules ?? []];
		}
	}
}
