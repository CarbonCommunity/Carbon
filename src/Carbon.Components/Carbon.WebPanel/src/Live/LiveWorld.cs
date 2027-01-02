using System.Diagnostics;
using Facepunch;
using Network;
using Network.Visibility;
using Group = Network.Visibility.Group;

namespace Carbon;

/// <summary>
/// Shows panels what happens around their camera, out of what the game tells players there. The game sorts entities into cells and sends each player
/// what is in the cells near them. A camera gets the same cells, only next to the lists of the game instead of in them, so there is no player that
/// plugins could trip over and nothing gets packed the way Rust sends it.
/// <para>
/// The game says when something changed, see <see cref="LivePatches"/>, and that only gets noted. Ten times a second the newest state of what was
/// noted gets sent, however often it changed since. Everything has a share of the frame that it can't go over, and waits for the next one then.
/// </para>
/// </summary>
internal static partial class LiveWorld
{
	internal const string MessageName = "RPC_LiveWorld";

	/// <summary>Every view has a bit in <see cref="Cell.Views"/>.</summary>
	private const int MaxViews = 32;
	private const float TickEvery = 0.1f;
	/// <summary>What all views together may take of one frame (ms).</summary>
	private const double MsPerFrame = 0.5;
	/// <summary>The most effects in one tick. Nobody makes out more than that.</summary>
	private const int MaxEffects = 256;
	/// <summary>The same for what animals do.</summary>
	private const int MaxActs = 256;
	/// <summary>What players say in one tick, all of them together (bytes). That is more than a hundred who talk at once.</summary>
	private const int MaxVoiceBytes = 64 * 1024;
	/// <summary>Panels say where they look at least every few seconds, unless nobody looks at them (s).</summary>
	private const float ForgetAfter = 30f;
	/// <summary>The patches stay for a moment, because whoever leaves the map often comes back (s).</summary>
	private const float KeepPatchesFor = 60f;
	private const float CostEvery = 2f;
	/// <summary>Everything is off for good after this many errors.</summary>
	private const int MaxFailures = 3;

	/// <summary>Cells get looked up again this often, as new ones get made, and when the camera moved this far (s, m).</summary>
	private const float LookEvery = 1f;
	private const float LookAfter = 8f;
	/// <summary>A cell stays until it's this much farther away than where it came in, so that it doesn't come and go (m).</summary>
	private const float Hold = 24f;

	private const float MinRadius = 50f;
	/// <summary>How far away the smaller things show at most, and those in caves and rooms. The rest shows as far as the panel wants (m).</summary>
	private const float SmallRadius = 100f;
	private const float MediumRadius = 220f;
	private const float RoomRadius = 100f;

	/// <summary>Layers of the game's cells, see NetworkVisibilityGrid.PositionToLayer.</summary>
	private const int SmallLayer = 0;
	private const int MediumLayer = 1;
	private const int LargeLayer = 2;
	private const int CaveLayer = 3;
	private const int TunnelLayer = 4;
	private const int DeepSeaLayer = 5;
	/// <summary>Groups of the game that aren't cells.</summary>
	private const uint EverywhereGroup = 0;
	private const uint MainIslandGroup = 2;
	private const uint DeepSeaGroup = 3;

	/// <summary>A cell that someone sees.</summary>
	internal sealed class Cell : Pool.IPooled
	{
		public Group Group;
		/// <summary>One bit for each view.</summary>
		public uint Views;

		public void EnterPool()
		{
			Group = null;
			Views = 0;
		}

		public void LeavePool()
		{
		}
	}

	private struct Change
	{
		public BaseEntity Entity;
		/// <summary>Otherwise it only moved.</summary>
		public bool IsWhole;
	}

	private struct Departure
	{
		public ulong Id;
		public uint Cell;
		public LiveEnd End;
	}

	private struct Happening
	{
		public uint Look;
		public byte Type;
		public ulong Entity;
		public Vector3 Position;
		public Vector3 Normal;
		public float Scale;
		public int Number;
		public uint Views;
	}

	private struct Act
	{
		public ulong Id;
		public uint Animation;
		public uint Views;
	}

	/// <summary>Its bytes are in <see cref="voices"/>.</summary>
	private struct Spoken
	{
		public ulong Id;
		public int Start;
		public int Length;
		public uint Views;
	}

	/// <summary>The game sends the positions of all players in one go, so they get compared instead.</summary>
	private sealed class Walker : Pool.IPooled
	{
		public BasePlayer Player;
		public Vector3 Position;
		public Vector3 Angles;
		public int State;
		public bool IsShown;

		public void EnterPool()
		{
			Player = null;
			Position = Angles = default;
			State = 0;
			IsShown = false;
		}

		public void LeavePool()
		{
		}
	}

	private static readonly LiveView[] views = new LiveView[MaxViews];
	private static int viewCount;
	private static readonly Dictionary<uint, Cell> cells = [];

	private static Dictionary<ulong, Change> changed = [];
	private static readonly List<Change> changes = [];
	private static readonly List<Departure> departures = [];
	private static readonly List<Happening> happenings = [];
	private static readonly List<Act> acts = [];
	private static readonly List<Spoken> spoken = [];
	private static readonly LiveWriter voices = new();
	private static readonly Dictionary<ulong, Walker> walkers = [];
	private static readonly List<ulong> goneWalkers = [];
	private static readonly ListHashSet<Group> near = [];

	private static readonly LiveWriter record = new();
	private static readonly List<LiveLook> recordLooks = [];
	private static readonly List<ItemDefinition> recordItems = [];

	private static bool isTicking;
	private static int changesAt;
	private static float nextTick;
	private static float patchedUntil;
	private static int mainThread;
	private static int failures;

	private static long costTicks;
	private static long costMost;
	private static int costFrames;
	private static float nextCost;

	public static void Frame()
	{
		var now = Time.realtimeSinceStartup;
		if (viewCount == 0)
		{
			if (now >= patchedUntil)
			{
				LivePatches.RemoveNext();
			}
			return;
		}

		var started = Stopwatch.GetTimestamp();
		try
		{
			if (!prepared.IsCompleted)
			{
				return;
			}
			if (!LivePatches.AreOn)
			{
				// Each takes a few milliseconds, so one in a frame. Only then does it make sense to look at what there is.
				LivePatches.AddNext();
				return;
			}
			var budget = new FrameBudget(MsPerFrame);
			LookAround(now);
			Tick(now, ref budget);
			LoadCells(ref budget);
			CountCost(started, now);
		}
		catch (Exception ex)
		{
			Fail(ex);
		}
	}

	private static void Tick(float now, ref FrameBudget budget)
	{
		if (!isTicking)
		{
			if (now < nextTick)
			{
				return;
			}
			nextTick = Mathf.Max(nextTick + TickEvery, now);
			isTicking = true;
			changesAt = 0;
			changes.Clear();
			foreach (var change in changed.Values)
			{
				changes.Add(change);
			}
			changed.Clear();
			SendDepartures();
		}

		while (changesAt < changes.Count)
		{
			if (budget.IsSpent)
			{
				return;
			}
			SendChange(changes[changesAt++]);
		}
		isTicking = false;
		// Unity's objects would stay in memory after they are destroyed.
		changes.Clear();

		SendWalkers();
		SendHappenings();
		SendActs();
		SendVoices();
		foreach (var view in views)
		{
			view?.Send();
		}
	}

	/// <summary>Everyone gets some of it in turn, starting with someone else each time.</summary>
	private static void LoadCells(ref FrameBudget budget)
	{
		var first = Time.frameCount % MaxViews;
		for (int i = 0; i < MaxViews && !budget.IsSpent; i++)
		{
			views[(first + i) % MaxViews]?.LoadCells(ref budget);
		}
	}

	private static void CountCost(long started, float now)
	{
		var took = Stopwatch.GetTimestamp() - started;
		costTicks += took;
		costMost = Math.Max(costMost, took);
		costFrames++;
		if (now < nextCost)
		{
			return;
		}
		var toMs = 1000.0 / Stopwatch.Frequency;
		record.Length = 0;
		record.Write((byte)LiveRecord.Cost);
		record.Write((float)(costTicks * toMs / costFrames));
		record.Write((float)(costMost * toMs));
		record.Write((byte)viewCount);
		SendRecord(uint.MaxValue);
		costTicks = costMost = costFrames = 0;
		nextCost = now + CostEvery;
	}
}
