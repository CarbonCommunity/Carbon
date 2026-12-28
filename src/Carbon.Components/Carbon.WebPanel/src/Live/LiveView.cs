using Group = Network.Visibility.Group;

namespace Carbon;

/// <summary>
/// Someone who watches the live map, with where their camera is. It sees what a player who stands there gets sent, only farther if they want.
/// </summary>
internal sealed partial class LiveView(BridgeConnection connection, int number)
{
	/// <summary>What is on its way to them at most, before new cells wait, and before they miss changes until they caught up (bytes).</summary>
	private const uint LoadAhead = 256 * 1024;
	private const uint MostAhead = 1024 * 1024;
	/// <summary>Messages get sent when they are this long, or at the end of a tick (bytes).</summary>
	private const int PartLength = 48 * 1024;

	private readonly struct Waiting(Group group, float distance)
	{
		public readonly Group Group = group;
		public readonly float Distance = distance;
	}

	public readonly BridgeConnection Connection = connection;
	/// <summary>Connections get used again for someone else, so all of these have to be the same still.</summary>
	private readonly int id = connection.Id;
	private readonly object account = connection.Reference;
	/// <summary>In the bits of <see cref="LiveWorld.Cell.Views"/>.</summary>
	public readonly int Number = number;
	public uint Bit => 1u << Number;

	public Vector3 Place;
	public float Radius;
	/// <summary>When they last said where they look (s).</summary>
	public float HeardAt;
	/// <summary>Where they were when the cells were last looked up, and when to do so again (s).</summary>
	public Vector3 CellsPlace;
	public float CellsUntil;
	public bool MaySeePlayers;

	/// <summary>The cells they see, by the ID of the game's group.</summary>
	public readonly Dictionary<uint, Group> Cells = [];

	private readonly List<Waiting> waiting = [];
	private Group loading;
	private int loadingAt;

	private readonly LiveWriter output = new();
	private readonly HashSet<uint> looks = [];
	private readonly HashSet<int> items = [];
	private uint sent;
	private uint seen;

	/// <summary>Their connection is too slow for what happens there. They miss changes now, and get all of it again once it's through.</summary>
	public bool IsBehind { get; private set; }

	public bool IsAlive => WebControlPanel.server != null && Connection.Id == id && Connection.Reference == account
		&& WebControlPanel.server.Connections.TryGetValue(id, out var current) && current == Connection;

	public bool IsLoading => loading != null || waiting.Count > 0;

	private uint Ahead => sent - seen;

	/// <summary>They tell how much of it arrived.</summary>
	public void OnSeen(uint total)
	{
		if (sent - total > Ahead)
		{
			return;
		}
		seen = total;
		if (IsBehind && Ahead < LoadAhead)
		{
			IsBehind = false;
			LoadAgain();
		}
	}
}
