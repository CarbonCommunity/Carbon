namespace Carbon;

public static partial class WebControlPanel
{
	public class LiveMapConfig
	{
		/// <summary>Whether the 3D map of the panel can show what happens on the server as it happens.</summary>
		public bool Enabled = true;
		/// <summary>Most people who watch at once, up to 32. The server does nothing for it while nobody does.</summary>
		public int MaxViewers = 10;
		/// <summary>How far around the camera things show at most, in meters.</summary>
		public float MaxRadius = 400f;
		/// <summary>Whether those with map_voices can hear what players around the camera say.</summary>
		public bool Voices = true;
	}

	/// <summary>
	/// Where the camera of the live map is, sent again whenever it moved, and every few seconds, and whether to send voices, which older panels
	/// don't say. The answers are a <see cref="LiveRecord"/> each.
	/// </summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapEntities)]
	private static void RPC_LiveLook(BridgeRead read)
	{
		var place = new Vector3(read.Float(), read.Float(), read.Float());
		var radius = read.Float();
		var wantsVoices = read.Unread > 0 && read.Bool();
		if (IsFinite(place.x) && IsFinite(place.y) && IsFinite(place.z) && IsFinite(radius) && Community.IsServerInitialized)
		{
			LiveWorld.Look(read.Connection, place, radius, wantsVoices);
		}
	}

	/// <summary>How much of what was sent has arrived, so that a slow connection doesn't fall further and further behind.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapEntities)]
	private static void RPC_LiveSeen(BridgeRead read)
	{
		LiveWorld.OnSeen(read.Connection, read.UInt32());
	}

	[WebCall]
	private static void RPC_LiveStop(BridgeRead read)
	{
		LiveWorld.Stop(read.Connection);
	}
}
