using Rust.Ai.Gen2;
using Connection = Network.Connection;

namespace Carbon.Core;

#pragma warning disable IDE0051

public partial class CorePlugin
{
	internal static object IOnBasePlayerAttacked(BasePlayer basePlayer, HitInfo hitInfo)
	{
		if (!Community.IsServerInitialized || _isPlayerTakingDamage || basePlayer == null || hitInfo == null || basePlayer.IsDead() || basePlayer is NPCPlayer)
		{
			return null;
		}

		// OnEntityTakeDamage
		if (HookCaller.CallStaticHook(952055589, basePlayer, hitInfo) != null)
		{
			return Cache.True;
		}

		_isPlayerTakingDamage = true;

		try
		{
			basePlayer.OnAttacked(hitInfo);
		}
		finally
		{
			_isPlayerTakingDamage = false;
		}

		return Cache.True;
	}
	internal static object IOnBasePlayerHurt(BasePlayer basePlayer, HitInfo hitInfo)
	{
		if (!_isPlayerTakingDamage)
		{
			// OnEntityTakeDamage
			return HookCaller.CallStaticHook(952055589, basePlayer, hitInfo);
		}

		return null;
	}
	internal static object IOnBaseCombatEntityHurt(BaseCombatEntity entity, HitInfo hitInfo)
	{
		if (entity is not BasePlayer and not LivestockAnimal)
		{
			// OnEntityTakeDamage
			return HookCaller.CallStaticHook(952055589, entity, hitInfo);
		}

		return null;
	}
	internal static object ICanPickupEntity(BasePlayer basePlayer, DoorCloser entity)
	{
		// CanPickupEntity
		if (HookCaller.CallStaticHook(861710679, basePlayer, entity) is bool result)
		{
			return result;
		}

		return null;
	}

	/// <summary>Fired with the player id and language, right before OnPlayerLanguageChanged.</summary>
	public static event Action<string, string> PlayerLanguageChanged;

	private void OnPlayerSetInfo(Connection connection, string key, string val)
	{
		switch (key)
		{
			case "global.language":
				PlayerLanguageChanged?.Invoke(connection.userid.ToString(), val);

				if (connection.player is BasePlayer player)
				{
					// OnPlayerLanguageChanged
					HookCaller.CallStaticHook(1945313578, player, val);
				}
				break;
		}
	}

	/// <summary>Fired when the game or a plugin puts a message in the game's chat history.</summary>
	public static event Action<ConVar.Chat.ChatEntry> ChatRecorded;

	internal static void IOnChatRecorded(ConVar.Chat.ChatEntry entry)
	{
		ChatRecorded?.Invoke(entry);
	}
}
