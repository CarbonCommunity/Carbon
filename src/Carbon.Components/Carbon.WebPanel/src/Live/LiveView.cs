using Facepunch;
using Group = Network.Visibility.Group;

namespace Carbon;

/// <summary>
/// Someone who watches the live map, with where their camera is. It sees what a player who stands there gets sent, only farther if they want.
/// From the pool, as its lists and its array of bytes grow large.
/// </summary>
internal sealed partial class LiveView : Pool.IPooled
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

	/// <summary>The closest are at the end, which is where they get taken from.</summary>
	private sealed class FarthestFirst : IComparer<Waiting>
	{
		public static readonly FarthestFirst Instance = new();

		public int Compare(Waiting a, Waiting b)
		{
			return b.Distance.CompareTo(a.Distance);
		}
	}

	public BridgeConnection Connection;
	/// <summary>Connections get used again for someone else, so all of these have to be the same still.</summary>
	private int id;
	private object account;
	/// <summary>In the bits of <see cref="LiveWorld.Cell.Views"/>.</summary>
	public int Number;
	public uint Bit => 1u << Number;

	public Vector3 Place;
	public float Radius;
	/// <summary>When they last said where they look (s).</summary>
	public float HeardAt;
	/// <summary>Where they were when the cells were last looked up, and when to do so again (s).</summary>
	public Vector3 CellsPlace;
	public float CellsUntil;
	public bool MaySeePlayers;
	/// <summary>The panel plays what players say. Older ones don't know how, and would stop at it.</summary>
	public bool WantsVoices;
	/// <summary>They want to hear players, and are allowed to.</summary>
	public bool MayHear;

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

	public void Start(BridgeConnection connection, int number)
	{
		Connection = connection;
		id = connection.Id;
		account = connection.Reference;
		Number = number;
		output.Write((byte)LiveRecord.Start);
		Send();
	}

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

	/// <summary>They can change at any time, so this is done again and again.</summary>
	public void UpdateRights()
	{
		MaySeePlayers = WebControlPanel.Account.HasPermission(Connection, WebControlPanel.PermissionTypes.PlayersView);
		MayHear = WantsVoices && MaySeePlayers && WebControlPanel.config.LiveMap.Voices && WebControlPanel.Account.HasPermission(Connection, WebControlPanel.PermissionTypes.MapVoices);
	}

	public void EnterPool()
	{
		Connection = null;
		id = 0;
		account = null;
		Number = 0;
		Place = CellsPlace = default;
		Radius = HeardAt = CellsUntil = 0f;
		MaySeePlayers = WantsVoices = MayHear = IsBehind = false;
		Cells.Clear();
		waiting.Clear();
		loading = null;
		loadingAt = 0;
		output.Length = 0;
		looks.Clear();
		items.Clear();
		sent = seen = 0;
	}

	public void LeavePool()
	{
	}
}
