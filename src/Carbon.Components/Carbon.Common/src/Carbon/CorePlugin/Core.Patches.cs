using HarmonyLib;

namespace Carbon.Core;

public partial class CorePlugin
{
	[AutoPatch(Silent = true), HarmonyPatch(typeof(BaseEntity), nameof(BaseEntity.Save))]
	public class BaseEntity_Save
	{
		public static void Postfix(BaseEntity __instance, BaseNetworkable.SaveInfo info)
		{
			if (!info.forDisk)
			{
				return;
			}
			if (!__instance.networkEntityScale)
			{
				return;
			}
			info.msg.baseEntity.scale = __instance.transform.localScale;
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(BaseEntity), nameof(BaseEntity.Load))]
	public class BaseEntity_Load
	{
		public static void Prefix(BaseEntity __instance, BaseNetworkable.LoadInfo info)
		{
			if (!info.fromDisk)
			{
				return;
			}
			if (info.msg.baseEntity == null)
			{
				return;
			}
			if (info.msg.baseEntity.scale == default)
			{
				return;
			}
			__instance.transform.localScale = info.msg.baseEntity.scale;
			__instance.networkEntityScale = true;
		}
	}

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
			return WorldExtras.Invincible.Count == 0 || !WorldExtras.Invincible.Contains(__instance);
		}
	}

	[AutoPatch(Silent = true), HarmonyPatch(typeof(IOEntity), nameof(IOEntity.AllowWireConnections))]
	public class IOEntity_AllowWireConnections
	{
		public static void Postfix(IOEntity __instance, ref bool __result)
		{
			if (__result && WorldExtras.Locked.Count != 0 && WorldExtras.Locked.Contains(__instance))
			{
				__result = false;
			}
		}
	}
}
