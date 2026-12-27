using System.Diagnostics;
using Facepunch;
using Network;
using Defines = Carbon.Core.Defines;

/*
 *
 * Copyright (c) 2026 Carbon Community, under the GNU v3 license rights
 *
 */

namespace Carbon.Components;

/// <summary>
/// Puts artificial load on a server, for its plugins to react to as they would to real players: fake players that move and take
/// damage, NPCs, entities spawned and killed, and entities serialized as they are for the network. Compares frame times
/// before and under load. Nothing it spawns is saved, and it's removed when the test ends, with the corpses it left.
/// The fake players' movement arrives as client packets do, from the packet reader on: decoding, input, movement validation. Their
/// connections are stand-ins without a socket, and they aren't in <see cref="BasePlayer.activePlayerList"/>: they must not count
/// towards the population the server advertises.
/// </summary>
public static class StressTest
{
	/// <summary>How much of what. Hits, spawns and snapshots are per frame, ticks per second for each player, loots per second in all.</summary>
	public struct Load
	{
		public int Players;
		public int Npcs;
		public int Hits;
		public int Spawns;
		public int Snapshots;
		public int Ticks;
		public int Loots;

		public static bool TryGetPreset(string name, out Load load)
		{
			switch (name?.ToLowerInvariant())
			{
				case "light":
					load = new Load { Players = 50, Npcs = 50, Hits = 5, Spawns = 0, Snapshots = 50, Ticks = 20, Loots = 5 };
					return true;

				case "medium":
					load = new Load { Players = 200, Npcs = 200, Hits = 30, Spawns = 1, Snapshots = 300, Ticks = 20, Loots = 20 };
					return true;

				case "heavy":
					load = new Load { Players = 500, Npcs = 500, Hits = 100, Spawns = 3, Snapshots = 1500, Ticks = 20, Loots = 50 };
					return true;

				default:
					load = default;
					return false;
			}
		}

		public override string ToString()
		{
			return $"{Players:n0} players, {Npcs:n0} NPCs; {Hits:n0} hits, {Spawns:n0} spawns and {Snapshots:n0} snapshots a frame, {Ticks:n0} ticks a second from each player, {Loots:n0} loots a second";
		}
	}

	/// <summary>Frame times over a stretch of time, in milliseconds.</summary>
	public struct FrameStats
	{
		public int Frames;
		public double Average;
		public double Median;
		public double P99;
		public double Max;
		public int Over33;
		public int Over100;

		public override string ToString()
		{
			return $"avg {Average:0.00}ms, median {Median:0.00}ms, p99 {P99:0.00}ms, max {Max:0.0}ms, {Over33:n0} over 33ms, {Over100:n0} over 100ms ({Frames:n0} frames)";
		}
	}

	/// <summary>A fake player, and what its client would keep.</summary>
	private sealed class Client
	{
		public BasePlayer Player;
		public Connection Connection;
		public PlayerTick LastTick;
		public Vector3 Position;
		public Vector3 Direction;
		public float LastSent;
		public BaseEntity Box;
	}

	private enum Stage
	{
		None,
		Baseline,
		Spawning,
		Settling,
		Running,
		Cleaning
	}

	public const int MaxPlayers = 2000;
	public const int MaxNpcs = 2000;

	private const string PlayerPrefab = "assets/prefabs/player/player.prefab";
	private const string WolfPrefab = "assets/rust.ai/agents/wolf/wolf2.prefab";
	private const string ScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/gen2/scientist2.shotgun.prefab";
	private const string BoxPrefab = "assets/prefabs/deployable/woodenbox/woodbox_deployed.prefab";

	private const float BaselineSeconds = 10f;
	private const float SettleSeconds = 15f;
	private const int SpawnsPerFrame = 5;
	private const int GroupSize = 10;
	private const float WalkSpeed = 4f;
	private const float MaxDesync = 3f;
	private const float BoxDistance = 2f;

	// Queued packets the network thread may still have to work off from the players joining when measuring starts
	private const int MaxQueuedWrites = 1000;
	private const double MaxSettleMs = 180000d;

	private const int UncappedFrameRate = 10000;

	// The server is considered overwhelmed, and the test ends, when frames take this long for that long
	private const double AbortFrameMs = 500d;
	private const double AbortAfterMs = 10000d;

	private static readonly List<Client> _players = new();
	private static readonly List<BaseEntity> _npcs = new();
	private static readonly Queue<BaseEntity> _boxes = new();
	private static readonly HashSet<BaseNetworkable> _previousCorpses = new();
	private static readonly Dictionary<BaseHookable, TimeSpan> _hookTimes = new();
	private static readonly List<double> _frames = new();

	private static System.Random _random;
	private static Load _load;
	private static Stage _stage;
	private static FrameStats _baseline;
	private static Vector3 _group;
	private static float _duration;
	private static int _attempts;
	private static int _previousLimit;
	private static int _playerCursor;
	private static int _entityCursor;
	private static ulong _connections;
	private static double _pendingTicks;
	private static long _ticksSent;
	private static double _pendingLoots;
	private static long _loots;
	private static long _looted;
	private static uint _openLoot;
#if FERRITE
	private static bool _profile;
	private static bool _capturing;
#endif
	private static int _replaced;
	private static double _slowMs;
	private static double _stageMs;

	private static long _lastFrame;
	private static double _measureMs;
	private static Action<FrameStats> _onMeasured;

	public static bool IsRunning => _stage != Stage.None;

	public static bool IsMeasuring => _onMeasured != null;

	/// <summary>
	/// Starts the load. Ends by itself <paramref name="seconds"/> after it built up, or runs until <see cref="Stop"/> when that's 0.
	/// With <paramref name="profile"/> it takes a capture with Ferrite's method profiler after measuring, still under load.
	/// </summary>
	/// <returns>Why it couldn't start, or null.</returns>
	public static string Start(Load load, float seconds, bool force, bool profile = false)
	{
		if (IsRunning)
		{
			return "a stress test is running already";
		}

		if (IsMeasuring)
		{
			return "frame times are being measured";
		}

		if (!Community.IsServerInitialized)
		{
			return "the server is still starting";
		}

		if (profile)
		{
			if (seconds <= 0)
			{
				return "-profile needs a duration";
			}

#if FERRITE
			if (!FerriteProfiler.IsLoaded)
			{
				return $"can't profile: {FerriteProfiler.WhyNotLoaded}";
			}
#else
			return "-profile needs Ferrite's method profiler. Run it with 0 seconds and use c.profile meanwhile";
#endif
		}

		// NPCs attack whoever is near, and everyone gets the lag
		if (!force && (BasePlayer.activePlayerList.Count > 0 || BasePlayer.sleepingPlayerList.Count > 0))
		{
			return $"this server has {BasePlayer.activePlayerList.Count:n0} connected and {BasePlayer.sleepingPlayerList.Count:n0} sleeping players, " +
			       "who would lag and could be killed by the NPCs. Use a copy of the server, or add -force";
		}

		load.Players = Mathf.Clamp(load.Players, 1, MaxPlayers);
		load.Npcs = Mathf.Clamp(load.Npcs, 0, MaxNpcs);
		load.Hits = Mathf.Clamp(load.Hits, 0, 10000);
		load.Spawns = Mathf.Clamp(load.Spawns, 0, 100);
		load.Snapshots = Mathf.Clamp(load.Snapshots, 0, 100000);
		load.Ticks = Mathf.Clamp(load.Ticks, 0, 100);
		load.Loots = load.Ticks > 0 ? Mathf.Clamp(load.Loots, 0, 1000) : 0;

		_load = load;
		_duration = seconds;
		_random = new System.Random(1337);
		_attempts = 0;
		_slowMs = 0;
		_replaced = 0;
		_pendingTicks = 0;
		_pendingLoots = 0;
		_openLoot = StringPool.Get("RPC_OpenLoot");
#if FERRITE
		_profile = profile;
		_capturing = false;
#endif

		// Under the usual cap a frame's time is mostly waiting, which would hide the load
		_previousLimit = ConVar.FPS.limit;
		ConVar.FPS.limit = UncappedFrameRate;

		_previousCorpses.Clear();
		_previousCorpses.UnionWith(BaseNetworkable.serverEntities.Where(IsCorpse));

		Attach();
		SetStage(Stage.Baseline);
		Measure(BaselineSeconds, stats =>
		{
			_baseline = stats;
			SetStage(Stage.Spawning);
		});
		return null;
	}

	/// <summary>Ends the load and removes everything it spawned.</summary>
	public static bool Stop()
	{
		if (_stage is Stage.None or Stage.Cleaning)
		{
			return false;
		}

		_onMeasured = null;
		SetStage(Stage.Cleaning);
		return true;
	}

	/// <summary>
	/// Measures frame times for <paramref name="seconds"/>, with or without load.
	/// </summary>
	/// <returns>Why it couldn't start, or null.</returns>
	public static string Measure(float seconds, Action<FrameStats> onDone)
	{
		if (IsMeasuring)
		{
			return "frame times are being measured already";
		}

		Attach();
		_frames.Clear();
		_measureMs = seconds * 1000d;
		_onMeasured = onDone;
		return null;
	}

	public static string GetStatus()
	{
		return IsRunning
			? $"{_stage}: {_load}. {_players.Count:n0} players and {_npcs.Count:n0} NPCs spawned, {_ticksSent:n0} ticks sent, {_replaced:n0} players replaced"
			: "No stress test is running";
	}

	private static void Attach()
	{
		var scheduler = Community.Runtime.Scheduler;
		scheduler.OnLateUpdate -= OnFrame;
		scheduler.OnLateUpdate += OnFrame;
		_lastFrame = 0;
	}

	private static void SetStage(Stage stage)
	{
		_stage = stage;
		_stageMs = 0;
	}

	private static void OnFrame()
	{
		var now = Stopwatch.GetTimestamp();
		var frameMs = _lastFrame == 0 ? 0d : (now - _lastFrame) * 1000d / Stopwatch.Frequency;
		_lastFrame = now;
		_stageMs += frameMs;

		if (IsMeasuring && frameMs > 0)
		{
			_frames.Add(frameMs);
			_measureMs -= frameMs;

			if (_measureMs <= 0)
			{
				var onMeasured = _onMeasured;
				_onMeasured = null;
				onMeasured(GetStats());
			}
		}

		switch (_stage)
		{
			case Stage.None:
				if (!IsMeasuring)
				{
					Community.Runtime.Scheduler.OnLateUpdate -= OnFrame;
				}
				return;

			case Stage.Baseline:
				return;

			case Stage.Cleaning:
				Clean();
				return;
		}

		_slowMs = frameMs > AbortFrameMs ? _slowMs + frameMs : 0;

		if (_slowMs > AbortAfterMs)
		{
			Logger.Warn($"Stress test ended early: frames took over {AbortFrameMs:0}ms for {AbortAfterMs / 1000d:0}s");
			Stop();
			return;
		}

		try
		{
			if (_stage == Stage.Spawning)
			{
				Spawn();
			}

			Drive();
		}
		catch (Exception ex)
		{
			Logger.Error("Stress test failed, ending it", ex);
			Stop();
			return;
		}

#if FERRITE
		if (_capturing && !FerriteProfiler.IsBusy)
		{
			_capturing = false;
			Stop();
			return;
		}
#endif

		if (_stage == Stage.Settling && _stageMs >= SettleSeconds * 1000d && (Net.sv.WriteQueueLength <= MaxQueuedWrites || _stageMs >= MaxSettleMs))
		{
			SetStage(Stage.Running);

			if (_duration <= 0)
			{
				Logger.Log("Stress test is at full load. It runs until c.stress.stop");
				return;
			}

			_onMeasured = null;
			_hookTimes.Clear();

			foreach (var plugin in GetHookables())
			{
				_hookTimes[plugin] = plugin.TotalHookTime;
			}

			_replaced = 0;
			_ticksSent = 0;
			_loots = 0;
			_looted = 0;
			Measure(_duration, stats =>
			{
				Report(stats);

#if FERRITE
				if (_profile)
				{
					var error = FerriteProfiler.Capture("carbon", 30, CorePlugin.OnFerriteCapture);

					if (error == null)
					{
						_capturing = true;
						return;
					}

					Logger.Warn($"Couldn't profile the stress test: {error}");
				}
#endif

				Stop();
			});
		}
	}

	private static void Spawn()
	{
		for (var i = 0; i < SpawnsPerFrame; i++)
		{
			if (_players.Count < _load.Players && _attempts < _load.Players * 2)
			{
				// Together in groups, as players are around bases and monuments
				if (_attempts++ % GroupSize == 0)
				{
					_group = GetRandomPoint();
				}

				if (CreateClient(GetPointNear(_group, 20f)) is { } client)
				{
					_players.Add(client);
				}
				continue;
			}

			if (_players.Count == 0)
			{
				throw new InvalidOperationException("no fake player could be spawned");
			}

			if (_npcs.Count < _load.Npcs && _attempts < _load.Players * 2 + _load.Npcs * 2)
			{
				_attempts++;

				// Half of them near players, to have someone to chase
				var index = _npcs.Count;
				var point = index % 2 == 0 && _players[index % _players.Count] is var target && IsAlive(target.Player)
					? GetPointNear(target.Player.transform.position, 25f)
					: GetRandomPoint();

				if (Create(index % 3 == 0 ? WolfPrefab : ScientistPrefab, point) is { } npc)
				{
					_npcs.Add(npc);
				}
				continue;
			}

			SetStage(Stage.Settling);
			return;
		}
	}

	private static void Drive()
	{
		if (_players.Count == 0)
		{
			return;
		}

		ReplaceLost();

		_pendingTicks = Math.Min(_pendingTicks + Time.deltaTime * (double)_load.Ticks * _players.Count, _players.Count);

		for (; _pendingTicks >= 1d; _pendingTicks--)
		{
			_playerCursor = (_playerCursor + 1) % _players.Count;

			if (IsAlive(_players[_playerCursor].Player))
			{
				SendTick(_players[_playerCursor]);
			}
		}

		_pendingLoots = Math.Min(_pendingLoots + Time.deltaTime * (double)_load.Loots, _players.Count);

		for (; _pendingLoots >= 1d; _pendingLoots--)
		{
			var client = _players[_random.Next(_players.Count)];

			if (IsAlive(client.Player))
			{
				SendLoot(client);
			}
		}

		for (var i = 0; i < _load.Hits; i++)
		{
			var player = _players[_random.Next(_players.Count)].Player;

			if (!IsAlive(player))
			{
				continue;
			}

			player.SetHealth(100f);
			player.Hurt(0.01f);
		}

		for (var i = 0; i < _load.Spawns; i++)
		{
			if (Create(BoxPrefab, GetPointNear(_players[_random.Next(_players.Count)].Position, 10f)) is { } box)
			{
				_boxes.Enqueue(box);
			}
		}

		while (_boxes.Count > _load.Spawns * 60)
		{
			Kill(_boxes.Dequeue());
		}

		for (var i = 0; i < _load.Snapshots; i++)
		{
			_entityCursor = (_entityCursor + 1) % (_players.Count + _npcs.Count);
			Serialize(_entityCursor < _players.Count ? _players[_entityCursor].Player : _npcs[_entityCursor - _players.Count]);
		}
	}

	private static Client CreateClient(Vector3 position)
	{
		if (Create(PlayerPrefab, position) is not BasePlayer player)
		{
			return null;
		}

		var angle = (float)_random.NextDouble() * Mathf.PI * 2f;
		var client = new Client
		{
			Player = player,
			Position = position,
			Direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)),
			LastSent = Time.realtimeSinceStartup
		};

		if (_load.Ticks > 0)
		{
			Connect(client);
		}

		return client;
	}

	// What BasePlayer.PlayerInit does for the player to be simulated as a connected one, without what makes it known as one
	private static void Connect(Client client)
	{
		var player = client.Player;
		var id = ++_connections;

		client.Connection = new Connection
		{
			// Steam's networking takes the lower half for the socket to send to: 0 is none, anything else could be a real player's
			guid = (0xCA4B0000UL + id) << 32,
			userid = player.userID,
			ownerid = player.userID,
			username = $"Stress {id}",
			os = "stress",
			ipaddress = "127.0.0.1:0",
			state = Connection.State.Connected,
			active = true,
			connected = true,
			player = player
		};
		client.LastTick = new PlayerTick
		{
			ShouldPool = false,
			inputState = new InputMessage { ShouldPool = false },
			modelState = new ModelState { ShouldPool = false },
			position = client.Position
		};

		BasePlayer.bots.Remove(player);
		player.net.OnConnected(client.Connection);
		BasePlayer.AddToPlayerCache(player, client.Connection, ref BasePlayer.PlayerStates);
		player.ResetTickPosition();
		player.lastTickTime = Time.time;
		player.lastReceivedTick ??= new PlayerTick { ShouldPool = false };

		if (ServerOcclusion.OcclusionEnabled && player.SupportsServerOcclusion())
		{
			player.OcclusionInitGroup(false);
		}

		player.net.StartSubscriber();
	}

	private static void Disconnect(Client client)
	{
		var player = client.Player;

		if (client.Connection == null || player is null)
		{
			return;
		}

		client.Connection.connected = false;
		client.Connection.active = false;
		client.Connection.state = Connection.State.Disconnected;

		// Has to happen for a destroyed one too: the server goes through its cache every frame
		if (player.ActivePlayerInd != -1)
		{
			BasePlayer.RemoveFromPlayerCache(player, ref BasePlayer.PlayerStates);
		}

		if (player.net != null)
		{
			if (ServerOcclusion.OcclusionEnabled && player != null && player.SupportsServerOcclusion())
			{
				player.OcclusionOnDisconnect();
			}

			player.net.OnDisconnected();
		}

		client.Connection = null;
	}

	// Players that died or got kicked, so the load stays the same
	private static void ReplaceLost()
	{
		for (var i = 0; i < _players.Count; i++)
		{
			var client = _players[i];

			if (IsAlive(client.Player) && (client.Connection == null || client.Player.net?.connection == client.Connection))
			{
				continue;
			}

			Remove(client);
			_replaced++;

			if (CreateClient(GetPointNear(client.Position, 20f)) is { } replacement)
			{
				_players[i] = replacement;
			}
		}
	}

	private static void Remove(Client client)
	{
		Disconnect(client);
		Kill(client.Player);
		Kill(client.Box);
	}

	private static void SendTick(Client client)
	{
		var player = client.Player;
		var now = Time.realtimeSinceStartup;
		var elapsed = Mathf.Min(now - client.LastSent, 0.25f);
		client.LastSent = now;

		// The server put it back or something blocks its way: go on from there, elsewhere
		if ((player.transform.position - client.Position).sqrMagnitude > MaxDesync * MaxDesync)
		{
			client.Position = player.transform.position;
			Turn();
		}

		var position = client.Position + client.Direction * (WalkSpeed * elapsed);
		position.y = TerrainMeta.HeightMap.GetHeight(position);

		if (position.y < 1f || Mathf.Abs(position.y - client.Position.y) > WalkSpeed * elapsed)
		{
			Turn();
			position = client.Position;
		}

		client.Position = position;

		if (_random.Next(100) == 0)
		{
			Turn();
		}

		var last = client.LastTick;
		var tick = Pool.Get<PlayerTick>();
		tick.inputState = Pool.Get<InputMessage>();
		tick.modelState = Pool.Get<ModelState>();
		tick.position = position;
		tick.eyePos = position + new Vector3(0f, 1.5f, 0f);
		tick.deltaMs = (uint)(elapsed * 1000f);
		tick.inputState.buttons = (int)BUTTON.FORWARD | (_random.Next(20) == 0 ? (int)BUTTON.USE : 0);
		tick.inputState.aimAngles = new Vector3((float)_random.NextDouble() * 20f - 10f, Mathf.Atan2(client.Direction.x, client.Direction.z) * Mathf.Rad2Deg, 0f);
		tick.inputState.mouseDelta = new Vector3((float)_random.NextDouble(), (float)_random.NextDouble(), 0f);
		tick.modelState.onground = true;
		tick.modelState.lookDir = client.Direction;

		var stream = Pool.Get<BufferStream>().Initialize();
		var read = Pool.Get<NetRead>();

		try
		{
			// As the client writes it and the server's packet handler reads it
			tick.WriteToStreamDelta(stream, last);

			var buffer = stream.GetBuffer();
			read.Start(client.Connection, buffer.AsSpan());
			player.OnReceivedTick(read);
			_ticksSent++;
		}
		finally
		{
			read.RemoveReference();
			stream.Dispose();
		}

		tick.CopyTo(last);
		tick.Dispose();

		void Turn()
		{
			var angle = (float)_random.NextDouble() * Mathf.PI * 2f;
			client.Direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
		}
	}

	// The player opens a box of its own in front of it, as the packet a client sends for it
	private static void SendLoot(Client client)
	{
		var player = client.Player;
		var position = player.transform.position + client.Direction * 1.2f;
		position.y = TerrainMeta.HeightMap.GetHeight(position);

		if (client.Box == null || client.Box.IsDestroyed)
		{
			client.Box = Create(BoxPrefab, position);
		}
		else if ((client.Box.transform.position - player.transform.position).sqrMagnitude > BoxDistance * BoxDistance)
		{
			client.Box.transform.position = position;
			client.Box.SendNetworkUpdate();
		}

		if (client.Box == null)
		{
			return;
		}

		player.EndLooting();

		Span<byte> buffer = stackalloc byte[12];
		BitConverter.TryWriteBytes(buffer, client.Box.net.ID.Value);
		BitConverter.TryWriteBytes(buffer[8..], _openLoot);

		var read = Pool.Get<NetRead>();

		try
		{
			read.Start(client.Connection, buffer);
			SingletonComponent<ServerMgr>.Instance.OnRPCMessage(new Message
			{
				type = Message.Type.RPCMessage,
				peer = Net.sv,
				read = read
			});
			_loots++;

			if (player.inventory.loot.entitySource == client.Box)
			{
				_looted++;
			}
		}
		finally
		{
			read.RemoveReference();
		}
	}

	private static void Serialize(BaseEntity entity)
	{
		if (entity == null || entity.IsDestroyed)
		{
			return;
		}

		var info = new BaseNetworkable.SaveInfo
		{
			forDisk = false,
			msg = Pool.Get<ProtoBuf.Entity>()
		};

		try
		{
			entity.Save(info);
		}
		finally
		{
			info.msg.Dispose();
		}
	}

	private static void Clean()
	{
		for (var i = 0; i < SpawnsPerFrame * 4; i++)
		{
			if (_boxes.Count > 0)
			{
				Kill(_boxes.Dequeue());
			}
			else if (_npcs.Count > 0)
			{
				Kill(_npcs[^1]);
				_npcs.RemoveAt(_npcs.Count - 1);
			}
			else if (_players.Count > 0)
			{
				Remove(_players[^1]);
				_players.RemoveAt(_players.Count - 1);
			}
			else
			{
				foreach (var corpse in BaseNetworkable.serverEntities.Where(x => IsCorpse(x) && !_previousCorpses.Contains(x)).ToArray())
				{
					Kill(corpse as BaseEntity);
				}

				_previousCorpses.Clear();
				_hookTimes.Clear();
				ConVar.FPS.limit = _previousLimit;
				SetStage(Stage.None);
				Logger.Log("Stress test ended, everything it spawned is removed");
				return;
			}
		}
	}

	private static void Report(FrameStats stats)
	{
		var seconds = stats.Frames * stats.Average / 1000d;
		var plugins = GetHookables()
			.Select(x => (x.Name, Time: (x.TotalHookTime - (_hookTimes.TryGetValue(x, out var before) ? before : default)).TotalMilliseconds))
			.Where(x => x.Time > 0)
			.OrderByDescending(x => x.Time)
			.Take(10)
			.Select(x => $"  {x.Time / Math.Max(stats.Frames, 1),8:0.000}ms a frame  {x.Name}");

		var report = $"Stress test: {_load}, for {seconds:0}s\n" +
		           $"  Before: {_baseline}\n" +
		           $"  Player ticks: {_ticksSent / Math.Max(seconds, 1d):n0} a second; {_replaced:n0} fake players replaced as they died or got kicked\n" +
		           $"  Loot requests: {_loots / Math.Max(seconds, 1d):n1} a second, {_looted:n0} of {_loots:n0} opened\n" +
		           $"  Under load: {stats}\n" +
		           $"Slowest plugins by hook time:\n{string.Join("\n", plugins)}";
		var file = Path.Combine(Defines.GetProfilesFolder(), $"stress-{DateTime.Now:yyMMdd_HHmmss}.txt");
		OsEx.File.Create(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}, {BaseNetworkable.serverEntities.Count:n0} entities, world size {World.Size}\n{report}\n");
		Logger.Log($"{report}\nSaved to '{file}'");
	}

	private static FrameStats GetStats()
	{
		if (_frames.Count == 0)
		{
			return default;
		}

		var sorted = _frames.ToArray();
		Array.Sort(sorted);

		return new FrameStats
		{
			Frames = sorted.Length,
			Average = sorted.Average(),
			Median = sorted[sorted.Length / 2],
			P99 = sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.99))],
			Max = sorted[^1],
			Over33 = sorted.Count(x => x > 1000d / 30d),
			Over100 = sorted.Count(x => x > 100d)
		};
	}

	private static IEnumerable<BaseHookable> GetHookables()
	{
		return ModLoader.Packages.Where(x => x.Plugins != null).SelectMany(x => x.Plugins);
	}

	private static BaseEntity Create(string prefab, Vector3 position)
	{
		var entity = GameManager.server.CreateEntity(prefab, position);

		if (entity == null)
		{
			return null;
		}

		entity.EnableSaving(false);
		entity.Spawn();
		return entity.IsDestroyed ? null : entity;
	}

	private static void Kill(BaseEntity entity)
	{
		if (entity != null && !entity.IsDestroyed)
		{
			entity.Kill();
		}
	}

	// Of NPCs, animals and fake players: real players' have their Steam ID
	private static bool IsCorpse(BaseNetworkable entity)
	{
		return entity switch
		{
			LootableCorpse corpse => !corpse.playerSteamID.IsSteamId(),
			DroppedItemContainer container => !container.playerSteamID.IsSteamId(),
			BaseCorpse => true,
			_ => false
		};
	}

	private static bool IsAlive(BasePlayer player)
	{
		return player != null && !player.IsDestroyed && !player.IsDead();
	}

	private static Vector3 GetRandomPoint()
	{
		var half = TerrainMeta.Size.x * 0.4f;

		for (var i = 0; i < 500; i++)
		{
			var point = new Vector3(((float)_random.NextDouble() * 2f - 1f) * half, 0f, ((float)_random.NextDouble() * 2f - 1f) * half);
			point.y = TerrainMeta.HeightMap.GetHeight(point);

			if (point.y > 2f)
			{
				return point;
			}
		}

		return Vector3.zero;
	}

	private static Vector3 GetPointNear(Vector3 center, float distance)
	{
		var point = center + new Vector3(((float)_random.NextDouble() * 2f - 1f) * distance, 0f, ((float)_random.NextDouble() * 2f - 1f) * distance);
		point.y = TerrainMeta.HeightMap.GetHeight(point);
		return point;
	}
}
