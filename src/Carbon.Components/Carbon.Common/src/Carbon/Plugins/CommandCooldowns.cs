namespace Carbon.Plugins;

/// <summary>Per-player command cooldowns.</summary>
public static class CommandCooldowns
{
	internal static Dictionary<BasePlayer, List<Cooldown>> Buffer = [];

	/// <summary>Checks, and by default starts, a cooldown. Returns true while the player is still cooling down.</summary>
	public static bool IsCooledDown(BasePlayer player, string command, int time, out float timeLeft, bool doCooldownIfNot = true, float appendMultiplier = 0.5f, bool doCooldownPenalty = false)
	{
		timeLeft = -1;

		if (time == 0 || player == null)
		{
			return false;
		}

		if (!Buffer.TryGetValue(player, out var cooldowns))
		{
			Buffer.Add(player, cooldowns = []);
		}

		var cooldown = cooldowns.FirstOrDefault(x => x.Command == command);

		if (cooldown == null)
		{
			cooldowns.Add(cooldown = new Cooldown { Command = command });
		}

		var timePassed = DateTime.Now - cooldown.LastCall;

		if (timePassed.TotalMilliseconds >= time)
		{
			if (doCooldownIfNot)
			{
				cooldown.LastCall = DateTime.Now;
			}

			return false;
		}

		timeLeft = (float)((time - timePassed.TotalMilliseconds) * 0.001f);

		if (doCooldownPenalty)
		{
			cooldown.LastCall = cooldown.LastCall.AddMilliseconds(time * appendMultiplier);
		}

		return true;
	}

	internal sealed class Cooldown
	{
		public string Command;
		public DateTime LastCall;
	}
}
