namespace Carbon.Plugins;

/// <summary>Carbon's default plugin base, fully Oxide-compatible. Use <see cref="VanillaPlugin"/> for plugins without Oxide.</summary>
public class CarbonPlugin : RustPlugin
{
	/// <inheritdoc cref="CommandCooldowns.IsCooledDown"/>
	public static bool IsCommandCooledDown(BasePlayer player, string command, int time, out float timeLeft, bool doCooldownIfNot = true, float appendMultiplier = 0.5f, bool doCooldownPenalty = false)
	{
		return CommandCooldowns.IsCooledDown(player, command, time, out timeLeft, doCooldownIfNot, appendMultiplier, doCooldownPenalty);
	}
}
