using Carbon.Components;

namespace Carbon.Hooks;

#pragma warning disable IDE0051

public partial class Category_Player
{
	public partial class Player_Hooks
	{
		[HookAttribute.Patch("OnMapZoneEnter", "OnMapZoneEnter", typeof(MapZoneTracker), "Enter")]
		[HookAttribute.Options(HookFlags.MetadataOnly)]

		[MetadataAttribute.Category("Player")]
		[MetadataAttribute.Info("Called when a player comes into a zone of the map.")]
		[MetadataAttribute.Parameter("player", typeof(BasePlayer))]
		[MetadataAttribute.Parameter("zone", typeof(MapZone))]
		[MetadataAttribute.Return(typeof(void), Discarded = true)]

		public class OnMapZoneEnter : Patch;
	}
}
