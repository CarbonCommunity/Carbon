namespace Carbon.Components;

/// <summary>Metadata of the hooks of <see cref="MapZones"/>, so they show up in hook listings.</summary>
public class MapHooks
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

	[HookAttribute.Patch("OnMapZoneEnter", "OnMapZoneEnter", typeof(MapZoneTracker), "Enter")]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Player")]
	[MetadataAttribute.Info("Called when a player comes into a zone of the map.")]
	[MetadataAttribute.Parameter("player", typeof(BasePlayer))]
	[MetadataAttribute.Parameter("zone", typeof(MapZone))]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnMapZoneEnter : Patch;

	[HookAttribute.Patch("OnMapZoneLeave", "OnMapZoneLeave", typeof(MapZoneTracker), "Leave")]
	[HookAttribute.Options(HookFlags.MetadataOnly)]
	[MetadataAttribute.Category("Player")]
	[MetadataAttribute.Info("Called when a player leaves a zone of the map, also by dying or disconnecting.")]
	[MetadataAttribute.Parameter("player", typeof(BasePlayer))]
	[MetadataAttribute.Parameter("zone", typeof(MapZone))]
	[MetadataAttribute.Return(typeof(void), Discarded = true)]
	public class OnMapZoneLeave : Patch;
}
