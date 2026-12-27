namespace Carbon.Components;

/// <summary>
/// Built-in messages of Carbon.
/// </summary>
public struct Localisation
{
	public static Dictionary<string, string> Phrases = new()
	{
		["cooldown_player"] = "You're cooled down. Please wait {0}.",
		["unknown_chat_cmd_1"] = "<color=orange>Unknown command:</color> {0}",
		["unknown_chat_cmd_2"] = "<color=orange>Unknown command:</color> {0}\n<size=12s>Suggesting: {1}</size>",
		["unknown_chat_cmd_separator_1"] = ", ",
		["unknown_chat_cmd_separator_2"] = " or ",
		["no_perm"] = "You aren't allowed to run this command.",
		["no_auth"] = $"You don't have the minimum auth level [{{0}}] required to execute this command [your level: {{1}}]."
	};

	/// <summary>Translates a phrase as (owner, key, player id). Null uses the built-in text.</summary>
	public static Func<BaseHookable, string, string, string> Translator { get; set; }

	public static string Get(string key, string playerId)
	{
		return Get(Community.Runtime.Core, Phrases, key, playerId);
	}
	internal static string Get(BaseHookable owner, Dictionary<string, string> phrases, string key, string playerId)
	{
		if (Translator?.Invoke(owner, key, playerId) is { } translated)
		{
			return translated;
		}

		return phrases != null && phrases.TryGetValue(key, out var phrase) ? phrase : key;
	}
	public static string Get(string key, string playerId, params object[] format)
	{
		return string.Format(Get(key, playerId), format);
	}
}
