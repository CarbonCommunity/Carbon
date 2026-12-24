using Carbon.Components;

namespace Carbon.Hooks;

#pragma warning disable IDE0051

public partial class Category_Player
{
	public partial class Player_Hooks
	{
		[HookAttribute.Patch("CanIgnoreMapZone", "CanIgnoreMapZone", typeof(MapZones), "IsStopped")]
		[HookAttribute.Options(HookFlags.MetadataOnly)]

		[MetadataAttribute.Category("Player")]
		[MetadataAttribute.Info("Called when a rule of a zone is about to stop a player: building, hurting players, raiding, looting sleepers or getting into a vehicle.")]
		[MetadataAttribute.Info("Return anything but null to let the player do it.")]
		[MetadataAttribute.Parameter("player", typeof(BasePlayer))]
		[MetadataAttribute.Parameter("zone", typeof(MapZone))]
		[MetadataAttribute.Parameter("rule", typeof(MapZoneRules))]

		public class CanIgnoreMapZone : Patch;
	}
}
