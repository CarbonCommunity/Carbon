using HarmonyLib;

namespace Carbon.Components;

public partial class MapCore
{
	/// <summary>Rust lets go of the map's file once the world is up, so what it holds for Carbon is read right before.</summary>
	[AutoPatch(Silent = true), HarmonyPatch(typeof(WorldSerialization), nameof(WorldSerialization.ClearMaps))]
	public class WorldSerialization_ClearMaps
	{
		public static void Prefix(WorldSerialization __instance)
		{
			WorldExtras.Read(__instance);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(BaseCombatEntity), nameof(BaseCombatEntity.Hurt), typeof(HitInfo))]
	public class BaseCombatEntity_Hurt
	{
		public static bool Prefix(BaseCombatEntity __instance)
		{
			return !WorldExtras.Has(WorldExtras.Invincible, __instance);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(IOEntity), nameof(IOEntity.AllowWireConnections))]
	public class IOEntity_AllowWireConnections
	{
		public static void Postfix(IOEntity __instance, ref bool __result)
		{
			if (__result && WorldExtras.Has(WorldExtras.Locked, __instance))
			{
				__result = false;
			}
		}
	}

	/// <summary>Deployables of a map stand on props, which Rust doesn't take for something to stand on.</summary>
	[AutoPatch(Silent = true), HarmonyPatch(typeof(DestroyOnGroundMissing), "OnGroundMissing")]
	public class DestroyOnGroundMissing_OnGroundMissing
	{
		public static bool Prefix(DestroyOnGroundMissing __instance)
		{
			return !WorldExtras.IsHeldUp(__instance.gameObject.ToBaseEntity());
		}
	}

	/// <summary>Elevators have a rule of their own for the same.</summary>
	[AutoPatch(Silent = true), HarmonyPatch(typeof(Elevator), nameof(Elevator.OnPhysicsNeighbourChanged))]
	public class Elevator_OnPhysicsNeighbourChanged
	{
		public static bool Prefix(Elevator __instance)
		{
			return !WorldExtras.IsHeldUp(__instance) && !WorldExtras.Has(WorldExtras.Locked, __instance);
		}
	}

	/// <summary>Also what players of the same team get a place near each other from.</summary>
	[AutoPatch(Silent = true), HarmonyPatch(typeof(SpawnHandler), nameof(SpawnHandler.GetSpawnPoint))]
	public class SpawnHandler_GetSpawnPoint
	{
		public static bool Prefix(ref BasePlayer.SpawnPoint __result)
		{
			if (WorldExtras.GetSpawnPoint() is not { } spawnPoint)
			{
				return true;
			}

			__result = spawnPoint;
			return false;
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(CardReader), nameof(CardReader.GrantCard))]
	public class CardReader_GrantCard
	{
		public static void Postfix(CardReader __instance)
		{
			WorldExtras.CloseReader(__instance);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(LootContainer), nameof(LootContainer.PopulateLoot))]
	public class LootContainer_PopulateLoot
	{
		public static bool Prefix(LootContainer __instance)
		{
			return !WorldExtras.FillLoot(__instance);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(NPCVendingMachine), nameof(NPCVendingMachine.SmartAddItemForSale))]
	public class NPCVendingMachine_SmartAddItemForSale
	{
		public static bool Prefix(NPCVendingMachine __instance, NPCVendingOrder.Entry ent)
		{
			return !WorldExtras.AddOrder(__instance, ent);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(NPCVendingMachine), nameof(NPCVendingMachine.Refill))]
	public class NPCVendingMachine_Refill
	{
		public static bool Prefix(NPCVendingMachine __instance)
		{
			return !WorldExtras.RefillShop(__instance);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(VendingMachine), nameof(VendingMachine.GetItemsToSell))]
	public class VendingMachine_GetItemsToSell
	{
		public static void Postfix(VendingMachine __instance, ProtoBuf.VendingMachine.SellOrder sellOrder, List<Item> items)
		{
			WorldExtras.LeaveOutSkins(__instance, sellOrder, items);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(HumanNPC), nameof(HumanNPC.ApplyLoot))]
	public class HumanNPC_ApplyLoot
	{
		public static bool Prefix(HumanNPC __instance, NPCPlayerCorpse corpse)
		{
			return !WorldExtras.FillCorpse(__instance, corpse);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(ScarecrowNPC), nameof(ScarecrowNPC.ApplyLoot))]
	public class ScarecrowNPC_ApplyLoot
	{
		public static bool Prefix(ScarecrowNPC __instance, NPCPlayerCorpse corpse)
		{
			return !WorldExtras.FillCorpse(__instance, corpse);
		}
	}

	/// <summary>The newer NPCs have no inventory, so this is where their corpse gets one.</summary>
	[AutoPatch(Silent = true), HarmonyPatch(typeof(LootableCorpse), nameof(LootableCorpse.TakeFrom), typeof(BaseEntity), typeof(ItemContainer))]
	public class LootableCorpse_TakeFrom
	{
		public static void Postfix(LootableCorpse __instance, BaseEntity fromEntity)
		{
			if (fromEntity is Rust.Ai.Gen2.BaseNPC2)
			{
				WorldExtras.FillCorpse(fromEntity, __instance);
			}
		}
	}
}
