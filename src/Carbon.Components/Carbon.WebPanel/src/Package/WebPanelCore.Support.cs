using HarmonyLib;

namespace Carbon.WebPanel;

public partial class WebPanelCore
{
	/// <summary>Breaks deployables that touch nothing, and those that need a building below them.</summary>
	[AutoPatch(Silent = true), HarmonyPatch(typeof(GroundWatch), nameof(GroundWatch.OnPhysicsNeighbourChanged))]
	public class GroundWatch_OnPhysicsNeighbourChanged
	{
		public static bool Prefix(GroundWatch __instance)
		{
			return !EntitySupport.IsKeptUp(__instance.baseEntity);
		}
	}

	/// <summary>Elevators have a rule of their own for the same.</summary>
	[AutoPatch(Silent = true), HarmonyPatch(typeof(Elevator), nameof(Elevator.OnPhysicsNeighbourChanged))]
	public class Elevator_OnPhysicsNeighbourChanged
	{
		public static bool Prefix(Elevator __instance)
		{
			return !EntitySupport.IsKeptUp(__instance);
		}
	}
}
