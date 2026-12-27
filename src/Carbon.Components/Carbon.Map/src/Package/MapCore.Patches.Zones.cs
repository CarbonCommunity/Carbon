using HarmonyLib;

namespace Carbon.Components;

/// <summary>The rules of <see cref="MapZones"/>. These are only applied while there are zones.</summary>
public partial class MapCore
{
	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(Planner), nameof(Planner.DoBuild), typeof(Construction.Target), typeof(Construction))]
	public class Planner_DoBuild_Zones
	{
		public static bool Prefix(Planner __instance, Construction.Target target, ref BaseEntity __result)
		{
			var position = target.entity != null && target.socket != null ? target.GetWorldPosition() : target.position;

			if (__instance.GetOwnerPlayer() is not { } player || !MapZones.IsStopped(player, position, MapZoneRules.NoBuild))
			{
				return true;
			}

			MapZoneTracker.ShowError(player, MapZoneTracker.NoBuildPhrase);
			__result = null;
			return false;
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(BasePlayer), nameof(BasePlayer.Hurt), typeof(HitInfo))]
	public class BasePlayer_Hurt_Zones
	{
		public static bool Prefix(BasePlayer __instance, HitInfo info)
		{
			if (__instance.IsNpc || info?.InitiatorPlayer is not { IsNpc: false } attacker || attacker == __instance)
			{
				return true;
			}

			if (MapZones.IsStopped(attacker, __instance.transform.position, MapZoneRules.NoPvp) ||
				MapZones.IsStopped(attacker, attacker.transform.position, MapZoneRules.NoPvp))
			{
				// Rust makes players bleed from it afterwards.
				info.damageTypes.ScaleAll(0f);
				return false;
			}

			// Rust itself only looks at its own safe zones here. It still has to mark the attacker as hostile.
			if (!__instance.IsHostile() && MapZones.GetAt(__instance.transform.position, MapZoneRules.SafeZone) != null)
			{
				info.damageTypes.ScaleAll(0f);
			}

			return true;
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(BaseCombatEntity), nameof(BaseCombatEntity.Hurt), typeof(HitInfo))]
	public class BaseCombatEntity_Hurt_Zones
	{
		public static bool Prefix(BaseCombatEntity __instance, HitInfo info)
		{
			// Players can still take down what they built themselves.
			if (__instance is not DecayEntity { OwnerID: not 0 } || info?.InitiatorPlayer is not { IsNpc: false } attacker || attacker.userID == __instance.OwnerID)
			{
				return true;
			}

			return !MapZones.IsStopped(attacker, __instance.transform.position, MapZoneRules.NoRaid);
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(DecayEntity), nameof(DecayEntity.OnDecay))]
	public class DecayEntity_OnDecay_Zones
	{
		public static bool Prefix(DecayEntity __instance)
		{
			if (MapZones.GetAt(__instance.transform.position, MapZoneRules.NoDecay) == null)
			{
				return true;
			}

			__instance.lastDecayTick = Engine.Time.time;
			return false;
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(BasePlayer), nameof(BasePlayer.CanBeLooted))]
	public class BasePlayer_CanBeLooted_Zones
	{
		public static void Postfix(BasePlayer __instance, BasePlayer player, ref bool __result)
		{
			if (!__result || !__instance.IsSleeping() || !MapZones.IsStopped(player, __instance.transform.position, MapZoneRules.NoSleeperLoot))
			{
				return;
			}

			__result = false;
			MapZoneTracker.ShowError(player, MapZoneTracker.NoSleeperLootPhrase);
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(BaseMountable), nameof(BaseMountable.AttemptMount))]
	public class BaseMountable_AttemptMount_Zones
	{
		public static bool Prefix(BaseMountable __instance, BasePlayer player)
		{
			// Chairs and slot machines are mountables too.
			if (player == null || player.IsNpc || (__instance as BaseVehicle ?? __instance.VehicleParent()) is not { } vehicle ||
				WorldExtras.GetKind(vehicle) != WorldExtras.PlacedKind.Vehicle ||
				!MapZones.IsStopped(player, vehicle.transform.position, MapZoneRules.NoVehicles))
			{
				return true;
			}

			MapZoneTracker.ShowError(player, MapZoneTracker.NoVehiclesPhrase);
			return false;
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(BasePlayer), nameof(BasePlayer.InSafeZone))]
	public class BasePlayer_InSafeZone_Zones
	{
		public static void Postfix(BasePlayer __instance, ref bool __result)
		{
			if (!__result && MapZones.GetAt(__instance.transform.position, MapZoneRules.SafeZone) != null)
			{
				__result = BaseGameMode.GetActiveGameMode(serverside: true) is not { safeZone: false };
			}
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(BaseEntity), nameof(BaseEntity.radiationLevel), MethodType.Getter)]
	public class BaseEntity_RadiationLevel_Zones
	{
		public static void Postfix(BaseEntity __instance, ref float __result)
		{
			if (__instance is BasePlayer player)
			{
				__result = Mathf.Max(__result, MapZones.GetRadiation(player));
			}
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(BasePlayer), nameof(BasePlayer.currentComfort), MethodType.Getter)]
	public class BasePlayer_CurrentComfort_Zones
	{
		public static void Postfix(BasePlayer __instance, ref float __result)
		{
			__result = Mathf.Max(__result, MapZones.GetComfort(__instance));
		}
	}

	[AutoPatch(Silent = true, Order = AutoPatchAttribute.Orders.Delayed), HarmonyPatch(typeof(BaseEntity), nameof(BaseEntity.currentTemperature), MethodType.Getter)]
	public class BaseEntity_CurrentTemperature_Zones
	{
		public static void Postfix(BaseEntity __instance, ref float __result)
		{
			if (__instance is BasePlayer player && MapZones.GetTemperature(player) is { } temperature)
			{
				__result = temperature;
			}
		}
	}
}
