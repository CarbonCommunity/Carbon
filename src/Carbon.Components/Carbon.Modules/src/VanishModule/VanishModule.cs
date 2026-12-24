using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Carbon.Base;
using Carbon.Components;
using Facepunch;
using HarmonyLib;
using JetBrains.Annotations;
using Network;
using Newtonsoft.Json;
using Rust;
using Rust.Ai;
using UnityEngine;
#if FERRITE
using Object = Ferrite.Object;
#else
using Object = UnityEngine.Object;
#endif
using Carbon.Plugins;

namespace Carbon.Modules;

/// <summary>Lets admins turn invisible with /vanish.</summary>
/// <remarks>You need the vanish.allow permission, even as a server owner.</remarks>
public partial class VanishModule : CarbonModule<VanishConfig, EmptyModuleData>
{
	private static VanishModule Singleton;

	public override string Name => "Vanish";
	public override Type Type => typeof(VanishModule);
	public override VersionNumber Version => new(1, 0, 0);
	public override bool ForceModded => false;
	public override bool EnabledByDefault => false;

	private readonly CUI.Handler Handler = new();

	private Dictionary<ulong, Vector3> _vanishedPlayers = new(500);
	private BasePlayer _lastLooter;

	private readonly GameObjectRef _drownEffect = new() { guid = "28ad47c8e6d313742a7a2740674a25b5" };
	private readonly GameObjectRef _fallDamageEffect = new() { guid = "ca14ed027d5924003b1c5d9e523a5fce" };
	private readonly GameObjectRef _emptyEffect = new();

	public override void OnServerInit(bool initial)
	{
		Singleton = this;
		base.OnServerInit(initial);

		if (!initial) return;

		OnEnabled(true);
	}
	public override void OnEnabled(bool initialized)
	{
		base.OnEnabled(initialized);

		if (!initialized) return;

		AccessControl.Current.Register(ConfigInstance.VanishPermission, this);
		AccessControl.Current.Register(ConfigInstance.VanishUnlockWhileVanishedPermission, this);
		AccessControl.Current.Register(ConfigInstance.PermanentVanishPermission, this);

		Community.Runtime.Core.cmd.AddCommand(ConfigInstance.VanishCommand, this, nameof(Vanish), rules: [new AccessAttribute(ConfigInstance.VanishPermission)]);
	}
	public override void OnDisabled(bool initialized)
	{
		base.OnDisabled(initialized);

		foreach (var playerId in _vanishedPlayers.Keys.ToArray())
		{
			var player = BasePlayer.FindByID(playerId);
			if (player != null)
			{
				DoVanish(player, false, ignorePermanentVanish: true);
			}
		}

		_vanishedPlayers.Clear();
	}

	public bool IsPlayerVanished(ulong playerId) => _vanishedPlayers.ContainsKey(playerId);
	public bool IsPlayerVanished(BasePlayer player) => player != null && _vanishedPlayers.ContainsKey(player.userID);

	public Vector3 GetVanishedPlayerPosition(ulong playerId) => _vanishedPlayers.TryGetValue(playerId, out var position) ? position : Vector3.zero;
	public Vector3 GetVanishedPlayerPosition(BasePlayer player) => player != null && _vanishedPlayers.TryGetValue(player.userID, out var position) ? position : Vector3.zero;

	private object CanUseLockedEntity(BasePlayer player, BaseLock @lock)
	{
		if (_vanishedPlayers.ContainsKey(player.userID)
			&& AccessControl.Current.Allows(player.UserIDString, ConfigInstance.VanishUnlockWhileVanishedPermission))
		{
			return true;
		}

		return null;
	}
	private object OnPlayerAttack(BasePlayer player, HitInfo hit)
	{
		if (hit == null || hit.Initiator == null || hit.HitEntity == null) return null;

		if (hit.Initiator is BasePlayer attacker && hit.HitEntity.OwnerID != attacker.userID)
		{
			if (!ConfigInstance.CanDamageWhenVanished && _vanishedPlayers.ContainsKey(attacker.userID))
			{
				player.ChatMessage($"You're vanished. You may not damage this entity owned by {BasePlayer.FindByID(hit.HitEntity.OwnerID)?.displayName ?? hit.HitEntity.OwnerID.ToString()}.");
				return false;
			}
		}

		return null;
	}
	private object CanBradleyApcTarget(BradleyAPC apc, BasePlayer player)
	{
		if (_vanishedPlayers.ContainsKey(player.userID))
		{
			return false;
		}

		return null;
	}
	private void OnPlayerSleepEnded(BasePlayer self)
	{
		if (AccessControl.Current.Allows(self.UserIDString, ConfigInstance.PermanentVanishPermission, adminByDefault: false))
		{
			DoVanish(self, true);
			return;
		}

		if (!_vanishedPlayers.ContainsKey(self.userID))
		{
			return;
		}
		DoVanish(self, true);
	}

	private void CanLootEntity(BasePlayer player, ContainerIOEntity container)
	{
		_lastLooter = player;
	}

	private static void SendEffectTo(string effect, BasePlayer player)
	{
		if (player == null)
		{
			return;
		}

		using var effectInstance = Facepunch.Pool.Get<Effect>();
		effectInstance.Init(Effect.Type.Generic, player, 0, Vector3.up, Vector3.zero);
		effectInstance.pooledstringid = StringPool.Get(effect);

		var netWrite = Net.sv.StartWrite();
		netWrite.PacketID(Message.Type.Effect);
		effectInstance.WriteToStream(netWrite);
		netWrite.Send(new SendInfo(player.net.connection));
	}

	public void DoVanish(BasePlayer player, bool wants, bool withUI = true, bool toggleNoclip = true, bool ignorePermanentVanish = false)
	{
		if (player == null) return;
		var wasVanished = _vanishedPlayers.ContainsKey(player.userID);
		if (!wants && !wasVanished) return;

		if (!wants && _vanishedPlayers.TryGetValue(player.userID, out var originalPosition))
		{
			if (!ignorePermanentVanish && AccessControl.Current.Allows(player.UserIDString, ConfigInstance.PermanentVanishPermission, adminByDefault: false))
			{
				player.ChatMessage("You're permanently vanished due to your permission and/or group.");
				return;
			}

			_vanishedPlayers.Remove(player.userID);
			if (ConfigInstance.TeleportBackOnUnvanish)
			{
				player.Teleport(originalPosition);
			}
		}
		else if(wants && !wasVanished)
		{
			_vanishedPlayers.Add(player.userID, player.transform.position);
		}

		if (wants)
		{
			_clearTriggers(player);

			player.PauseFlyHackDetection(float.MaxValue);
			player.PauseSpeedHackDetection(float.MaxValue);
			player.PauseTickDistanceDetection(float.MaxValue);
			player.PauseVehicleNoClipDetection(float.MaxValue);
			AntiHack.ShouldIgnore(player);

			player.fallDamageEffect = _emptyEffect;
			player.drownEffect = _emptyEffect;

			player._limitedNetworking = true;
			player.syncPosition = false;
			player.isInvisible = true;

			if (!BasePlayer.invisPlayers.Contains(player))
			{
				BasePlayer.invisPlayers.Add(player);
			}

			BaseEntity.Query.Server.RemovePlayer(player);
			player.DisablePlayerCollider();

			var subscribers = player.net.group.subscribers;
			for (var i = 0; i < subscribers.Count; i++)
			{
				var subscriber = subscribers[i];
				if (subscriber != player.net.connection && subscriber.player is BasePlayer observer && !observer.IsSpectating())
				{
					player.DestroyOnClient(subscriber);
				}
			}

			if (ServerOcclusion.OcclusionEnabled)
			{
				player.OcclusionMakeSubscribersForget();
			}

			player.transform.localScale = Vector3.zero;

			SimpleAIMemory.AddIgnorePlayer(player);

			if (!wasVanished && ConfigInstance.WhooshSoundOnVanish)
			{
				if (ConfigInstance.BroadcastVanishSounds)
				{
					Effect.server.Run(ConfigInstance.Effect.Vanishing, player.transform.position);
				}
				else
				{
					SendEffectTo(ConfigInstance.Effect.Vanishing, player);
				}
			}

			if (withUI) _drawUI(player);

			if (!wasVanished && ConfigInstance.EnableLogs) Puts($"{player} just vanished at {player.transform.position}");

			if (!wasVanished && ConfigInstance.ToggleNoclipOnVanish && toggleNoclip && player.net.connection.authLevel > 0 && !player.IsFlying)
			{
				player.SendConsoleCommand("noclip");
			}

			EnsureVanishComponent(player);

			// OnCarbonVanished
			if (!wasVanished) Carbon.HookCaller.CallStaticHook(778631450, player);
		}
		else
		{
			player.transform.localScale = Vector3.one;

			BasePlayer.ResetAntiHack(player, AntiHack.PlayerStates, AntiHack.PlayerNoclipStates, AntiHack.PlayerSpeedhackStates, AntiHack.PlayerFlyhackStates);
			player.syncPosition = true;
			player._limitedNetworking = false;
			player.isInvisible = false;
			BasePlayer.invisPlayers.Remove(player);

			BaseEntity.Query.Server.RemovePlayer(player);
			BaseEntity.Query.Server.AddPlayer(player);

			player.EnablePlayerCollider();
			player.SendNetworkUpdate();

			if (!ServerOcclusion.OcclusionEnabled)
			{
				var subscribers = player.net.group.subscribers;
				for (var i = 0; i < subscribers.Count; i++)
				{
					if (subscribers[i].player is BasePlayer observer && player.ShouldNetworkTo(observer))
					{
						player.SendAsSnapshotWithChildren(observer);
					}
				}
			}

			SimpleAIMemory.RemoveIgnorePlayer(player);

			player.drownEffect = _drownEffect;
			player.fallDamageEffect = _fallDamageEffect;

			player.ForceUpdateTriggers(enter: true, exit: false, invoke: true);

			var parent = player.GetParentEntity();
			if (parent)
			{
				foreach (var triggerParent in parent.GetComponentsInChildren<TriggerParent>())
				{
					triggerParent?.CheckAllParenting();
				}
			}

			if (ConfigInstance.GutshotScreamOnUnvanish)
			{
				if (ConfigInstance.BroadcastVanishSounds)
				{
					Effect.server.Run(ConfigInstance.Effect.Unvanishing, player.transform.position);
				}
				else
				{
					SendEffectTo(ConfigInstance.Effect.Unvanishing, player);
				}
			}

			using var cui = new CUI(Handler);
			cui.Destroy("vanishui", player);

			if (ConfigInstance.EnableLogs) Puts($"{player} unvanished at {player.transform.position}");

			if (ConfigInstance.ToggleNoclipOnUnvanish && toggleNoclip && player.net.connection.authLevel > 0 && player.IsFlying)
			{
				player.SendConsoleCommand("noclip");
			}

			DestroyVanishComponents(player);

			// OnCarbonUnvanished
			if (wasVanished) Carbon.HookCaller.CallStaticHook(3385747762, player);
		}
	}

	private static void EnsureVanishComponent(BasePlayer player)
	{
		if (player.GetComponentInChildren<VanishedPlayer>() != null)
		{
			return;
		}

		var vanishObject = new GameObject("Vanish Collider");
		vanishObject.transform.SetParent(player.transform, true);
		vanishObject.AddComponent<VanishedPlayer>().Init(player);
	}

	private static void DestroyVanishComponents(BasePlayer player)
	{
		foreach (var vanishMono in player.GetComponentsInChildren<VanishedPlayer>())
		{
			if (vanishMono != null)
			{
				Object.Destroy(vanishMono.gameObject);
			}
		}
	}

	private static bool IsValidInvisPlayerConnection(BasePlayer player)
	{
		try
		{
			return player != null && player.Connection != null && player.transform != null;
		}
		catch
		{
			return false;
		}
	}

	private void Vanish(BasePlayer player, string cmd, string[] args)
	{
		DoVanish(player, !_vanishedPlayers.ContainsKey(player.userID));
	}

	private void _clearTriggers(BasePlayer player)
	{
		if (player.triggers != null && player.triggers.Count > 0)
		{
			foreach (var trigger in player.triggers)
			{
				trigger.OnEntityLeave(player);
			}
		}

		foreach (var heli in BaseEntity.serverEntities.OfType<PatrolHelicopter>())
		{
			if (heli.myAI == null || heli.myAI.strafe_target != player)
			{
				continue;
			}
			Logger.Warn($"Patrol Helicopter at {heli.transform.position} ended player strafe for '{player.Connection}'");

			heli.myAI.State_OrbitStrafe_Leave();
			heli.myAI.State_Strafe_Leave();
		}
	}

	private void _drawUI(BasePlayer player)
	{
		using var cui = new CUI(Handler);
		var container = cui.CreateContainer("vanishui", parent: CUI.ClientPanels.Under, destroyUi: "vanishui");
		if (!string.IsNullOrEmpty(ConfigInstance.InvisibleText))
		{
			var textX = ConfigInstance.InvisibleTextAnchorX;
			var textY = ConfigInstance.InvisibleTextAnchorY;
			cui.CreateText(container, "vanishui", color: ConfigInstance.InvisibleTextColor, ConfigInstance.InvisibleText, ConfigInstance.InvisibleTextSize,
				xMin: textX[0], xMax: textX[1], yMin: textY[0], yMax: textY[1], align: ConfigInstance.InvisibleTextAnchor);
		}

		if (!string.IsNullOrEmpty(ConfigInstance.InvisibleIconUrl))
		{
			var anchorMin = ConfigInstance.InvisibleIconMinAnchor;
			var anchorMax = ConfigInstance.InvisibleIconMaxAnchor;
			var offsetMin = ConfigInstance.InvisibleIconMinOffset;
			var offsetMax = ConfigInstance.InvisibleIconMaxOffset;
			cui.CreateClientImage(container, "vanishui", ConfigInstance.InvisibleIconUrl, ConfigInstance.InvisibleIconColor,
				xMin: anchorMin[0], xMax: anchorMax[0], yMin: anchorMin[1], yMax: anchorMax[1],
				OxMin: offsetMin[0], OxMax: offsetMax[0], OyMin: offsetMin[1], OyMax: offsetMax[1]);
		}

		cui.Send(container, player);
	}

	public class VanishedPlayer : FacepunchBehaviour
	{
		public BasePlayer player;

		private void Start()
		{
			InvokeRepeating(nameof(UpdateNetworkGroups), 1f, 5f);
		}

		private void UpdateNetworkGroups()
		{
			if (player == null || !player.IsConnected) return;
			player.net.UpdateGroups(player.transform.position, player.networkRange);
		}

		public void Init(BasePlayer player)
		{
			this.player = player;
			gameObject.layer = (int)Rust.Layer.Reserved1;
			gameObject.transform.localPosition = Vector3.zero;
			gameObject.transform.localRotation = Quaternion.identity;

			var playerCollider = player.playerCollider;
			var vanishCollider = gameObject.AddComponent<CapsuleCollider>();
			vanishCollider.center = playerCollider.center;
			vanishCollider.radius = playerCollider.radius;
			vanishCollider.height = playerCollider.height;
			vanishCollider.direction = playerCollider.direction;
			vanishCollider.isTrigger = true;

			var colliders = Pool.Get<List<Collider>>();
			Vis.Components(gameObject.transform.position, vanishCollider.radius, colliders);

			foreach(var collider in colliders)
			{
				OnTriggerEnter(collider);
			}

			Pool.FreeUnmanaged(ref colliders);
		}

		private void OnTriggerEnter(Collider collider)
		{
			var parent = collider.gameObject.GetComponent<TriggerParent>();

			if (parent == null)
			{
				return;
			}

			parent.OnEntityEnter(player);
		}

		private void OnTriggerExit(Collider collider)
		{
			var parent = collider.gameObject.GetComponent<TriggerParent>();

			if (parent == null)
			{
				return;
			}

			parent.OnEntityLeave(player);
		}
	}

	#region Patches

	[AutoPatch, HarmonyPatch(typeof(Item), nameof(Item.SetItemOwnership), typeof(BasePlayer), typeof(Translate.Phrase))]
	public static class OwnershipPatch
	{
		[UsedImplicitly]
		public static bool Prefix(BasePlayer player, Translate.Phrase reason)
		{
			return !Singleton.IsPlayerVanished(player);
		}
	}

	[AutoPatch, HarmonyPatch(typeof(StorageContainer), nameof(StorageContainer.CanBeLooted), typeof(BasePlayer))]
	public static class StorageContainerPatch
	{
		[UsedImplicitly]
		[HarmonyPrefix]
		public static bool Prefix(ref bool __result, BasePlayer player)
		{
			if (player != null &&
			    Singleton != null && Singleton.IsEnabled() &&
			    Singleton.IsPlayerVanished(player) &&
			    AccessControl.Current.Allows(player.UserIDString, Singleton.ConfigInstance.VanishUnlockWhileVanishedPermission))
			{
				__result = true;
				return false;
			}

			return true;
		}
	}

	[AutoPatch, HarmonyPatch(typeof(BasePlayer), nameof(BasePlayer.Teleport), typeof(Vector3))]
	public static class TeleportPatch
	{
		[UsedImplicitly]
		[HarmonyPrefix]
		public static bool Prefix(BasePlayer __instance, Vector3 position)
		{
			if (Singleton == null || !Singleton.IsEnabled() || !Singleton.IsPlayerVanished(__instance)) return true;

			__instance.MovePosition(position, false);
			__instance.ClientRPC(RpcTarget.Player("ForcePositionTo", __instance), position);
			return false;
		}
	}

	[AutoPatch, HarmonyPatch(typeof(BaseEntity), "SignalBroadcast", typeof(BaseEntity.Signal), typeof(string), typeof(Connection), typeof(string), typeof(float))]
	public static class SignalBroadcastPatch
	{
		[UsedImplicitly]
		[HarmonyPrefix]
		public static bool Prefix(Connection sourceConnection)
		{
			if (sourceConnection == null) return true;
			return Singleton == null || !Singleton.IsEnabled() || !Singleton.IsPlayerVanished(sourceConnection.userid);
		}
	}

	[AutoPatch, HarmonyPatch(typeof(BaseNetworkable), nameof(BaseNetworkable.GetConnectionsWithin), typeof(Vector3), typeof(float), typeof(bool))]
	public static class GetConnectionsWithinPatch
	{
		[UsedImplicitly]
		[HarmonyTranspiler]
		public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
		{
			var matcher = new CodeMatcher(instructions, generator)
				.MatchStartForward(new CodeMatch(OpCodes.Ldsfld, AccessTools.Field(typeof(BasePlayer), nameof(BasePlayer.invisPlayers))))
				.ThrowIfInvalid("Could not find BasePlayer.invisPlayers in BaseNetworkable.GetConnectionsWithin")
				.MatchStartForward(CodeMatch.Calls(AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform))))
				.ThrowIfInvalid("Could not find invis player transform access in BaseNetworkable.GetConnectionsWithin");

			var transformCallIndex = matcher.Pos;
			matcher
				.MatchStartForward(CodeMatch.Calls(AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.sqrMagnitude))))
				.ThrowIfInvalid("Could not find invis player distance check in BaseNetworkable.GetConnectionsWithin");

			var codes = matcher.Instructions().ToList();
			var loadPlayerIndex = transformCallIndex - 1;
			var loadPlayerInstruction = codes[loadPlayerIndex];
			Label? continueLabel = null;
			for (var i = matcher.Pos; i < codes.Count; i++)
			{
				var instruction = codes[i];
				if ((instruction.opcode == OpCodes.Bgt_Un || instruction.opcode == OpCodes.Bgt_Un_S) && instruction.operand is Label label)
				{
					continueLabel = label;
					break;
				}
			}

			if (continueLabel == null)
			{
				throw new InvalidOperationException("Could not find invis player loop continue label in BaseNetworkable.GetConnectionsWithin");
			}

			codes.InsertRange(loadPlayerIndex, [
				new CodeInstruction(loadPlayerInstruction.opcode, loadPlayerInstruction.operand),
				new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(VanishModule), nameof(IsValidInvisPlayerConnection))),
				new CodeInstruction(OpCodes.Brfalse, continueLabel.Value)
			]);

			return codes;
		}
	}

	[AutoPatch, HarmonyPatch(typeof(EffectNetwork), "Send", typeof(Effect), typeof(EntityNetworkRange))]
	public static class EffectNetworkPatch
	{
		[UsedImplicitly]
		[HarmonyPrefix]
		public static bool Prefix(Effect effect, EntityNetworkRange networkRange)
		{
			if (effect == null || effect.source == 0) return true;
			return Singleton == null || !Singleton.IsEnabled() || !Singleton.IsPlayerVanished(effect.source);
		}
	}

	// Rust checks invisibility only for connected players here, so server occlusion would show a vanished player who disconnects.
	[AutoPatch, HarmonyPatch(typeof(BasePlayer), nameof(BasePlayer.OcclusionGatherFoundPairsToSend))]
	public static class OcclusionFoundPairsPatch
	{
		[UsedImplicitly]
		[HarmonyPostfix]
		public static void Postfix(BufferList<(BaseEntity from, BasePlayer to)> toSendPairs)
		{
			for (var i = toSendPairs.Count - 1; i >= 0; i--)
			{
				var (from, to) = toSendPairs[i];
				if (from is BasePlayer { isInvisible: true } && !to.IsSpectating())
				{
					to.lastPlayerVisibility.Remove(from.net.ID.Value);
					toSendPairs.RemoveAt(i);
				}
			}
		}
	}

	[AutoPatch, HarmonyPatch(typeof(StorageContainer), nameof(StorageContainer.ShouldRequireAuthIfNoCodelock))]
	private static class StorageContainerPatch2
	{
		[UsedImplicitly]
		[HarmonyPrefix]
		private static bool Prefix(ref bool __result, BaseEntity container)
		{
			if (container is not ContainerIOEntity)
				return true;

			if (Singleton == null || !Singleton.IsEnabled())
				return true;

			var player = Singleton._lastLooter;
			Singleton._lastLooter = null;

			if (player != null &&
			    Singleton.IsPlayerVanished(player) &&
			    AccessControl.Current.Allows(player.UserIDString, Singleton.ConfigInstance.VanishUnlockWhileVanishedPermission))
			{
				__result = false;
				return false;
			}

			return true;
		}
	}

	#endregion
}

public class VanishConfig
{
	/// <summary>The numbers InvisibleTextAnchor can have. Changing this text does nothing.</summary>
	[JsonProperty("[Anchor] Legend")]
	public string AnchorLegend => "(0=UpperLeft, 1=UpperCenter, 2=UpperRight, 3=MiddleLeft, 4=MiddleCenter, 5=MiddleRight, 6=LowerLeft, 7=LowerCenter, 8=LowerRight)";

	/// <summary>Permission to use vanish.</summary>
	public string VanishPermission = "vanish.allow";
	/// <summary>Permission to open locked doors and boxes while vanished.</summary>
	public string VanishUnlockWhileVanishedPermission = "vanish.unlock";
	/// <summary>Players with this permission vanish when they wake up and can't turn it off.</summary>
	public string PermanentVanishPermission = "vanish.permanent";
	/// <summary>Chat and console command that turns vanish on or off.</summary>
	public string VanishCommand = "vanish";
	/// <summary>Turns noclip on when you vanish, if you are an admin or moderator.</summary>
	public bool ToggleNoclipOnVanish = true;
	/// <summary>Turns noclip off when you reappear, if you are an admin or moderator.</summary>
	public bool ToggleNoclipOnUnvanish = false;

	/// <summary>Text on your screen while vanished. Empty hides it.</summary>
	public string InvisibleText = "You are currently invisible.";
	/// <summary>Font size of the text.</summary>
	public int InvisibleTextSize = 10;
	/// <summary>Color of the text, as hex.</summary>
	public string InvisibleTextColor = "#8bba49";
	/// <summary>Where the text sits in its area, 0 (upper left) to 8 (lower right).</summary>
	[JsonProperty("InvisibleTextAnchor [Anchor]")]
	public TextAnchor InvisibleTextAnchor = TextAnchor.LowerCenter;
	/// <summary>Left and right edge of the text area, as a share of the screen from 0 to 1.</summary>
	public float[] InvisibleTextAnchorX = [0, 1];
	/// <summary>Bottom and top edge of the text area, as a share of the screen from 0 to 1.</summary>
	public float[] InvisibleTextAnchorY = [0, 0.025f];

	/// <summary>URL of an icon on your screen while vanished. Empty for none.</summary>
	public string InvisibleIconUrl = "";
	/// <summary>Color of the icon: red, green, blue and opacity from 0 to 1.</summary>
	public string InvisibleIconColor = "1 1 1 0.3";
	/// <summary>Point on the screen the icon's lower left corner is measured from, 0 to 1.</summary>
	public float[] InvisibleIconMinAnchor = [0.5f, 0];
	/// <summary>Point on the screen the icon's upper right corner is measured from, 0 to 1.</summary>
	public float[] InvisibleIconMaxAnchor = [0.5f, 0];
	/// <summary>Distance of the icon's lower left corner from that point, in pixels.</summary>
	public float[] InvisibleIconMinOffset = [-350f, 15f];
	/// <summary>Distance of the icon's upper right corner from that point, in pixels.</summary>
	public float[] InvisibleIconMaxOffset = [-250f, 125];

	/// <summary>Effects played when you vanish and reappear.</summary>
	public EffectConfig Effect = new();

	/// <summary>Players nearby hear the effects too. Off plays them for you only.</summary>
	public bool BroadcastVanishSounds = false;
	/// <summary>Plays an effect when you vanish.</summary>
	public bool WhooshSoundOnVanish = true;
	/// <summary>Plays an effect when you reappear.</summary>
	public bool GutshotScreamOnUnvanish = true;
	/// <summary>Writes to the server console who vanished or reappeared, and where.</summary>
	public bool EnableLogs = true;
	/// <summary>Sends you back to where you vanished when you reappear.</summary>
	public bool TeleportBackOnUnvanish = false;
	/// <summary>Vanished players can do damage. Off, they can only damage what they own.</summary>
	public bool CanDamageWhenVanished = true;

	public class EffectConfig
	{
		/// <summary>Effect prefab played when you vanish.</summary>
		public string Vanishing = "assets/prefabs/npc/patrol helicopter/effects/rocket_fire.prefab";
		/// <summary>Effect prefab played when you reappear.</summary>
		public string Unvanishing = "assets/bundled/prefabs/fx/player/gutshot_scream.prefab";
	}
}
