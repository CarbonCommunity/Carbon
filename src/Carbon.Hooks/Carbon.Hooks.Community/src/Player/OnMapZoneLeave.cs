using Carbon.Components;

namespace Carbon.Hooks;

#pragma warning disable IDE0051

public partial class Category_Player
{
	public partial class Player_Hooks
	{
		[HookAttribute.Patch("OnMapZoneLeave", "OnMapZoneLeave", typeof(MapZoneTracker), "Leave")]
		[HookAttribute.Options(HookFlags.MetadataOnly)]

		[MetadataAttribute.Category("Player")]
		[MetadataAttribute.Info("Called when a player leaves a zone of the map, also by dying or disconnecting.")]
		[MetadataAttribute.Parameter("player", typeof(BasePlayer))]
		[MetadataAttribute.Parameter("zone", typeof(MapZone))]
		[MetadataAttribute.Return(typeof(void), Discarded = true)]

		public class OnMapZoneLeave : Patch;
	}
}
