using Facepunch;
using Rust.Ai.Gen2;

namespace Carbon.Components;

/// <summary>Follows players into and out of zones, sends them where a zone leads to, and keeps markers and NPCs of zones around.</summary>
public class MapZoneTracker : FacepunchBehaviour
{
	private const string NameMarkerPrefab = "assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab";
	private const string AreaMarkerPrefab = "assets/prefabs/tools/map/genericradiusmarker.prefab";

	/// <summary>A round over all players takes this many steps of a tenth of a second.</summary>
	private const int Steps = 5;

	/// <summary>The meters a circle on the map with a radius of 1 is wide from its middle: a square of the map.</summary>
	private const float AreaMarkerUnit = 146.28572f;

	/// <summary>NPCs don't appear closer to a player than this.</summary>
	private const float NpcDistance = 20f;

	private class Visitor : Pool.IPooled
	{
		public BasePlayer Player;
		public readonly List<MapZone> Zones = [];
		public readonly List<(MapZone Zone, uint Vital)> Vitals = [];

		/// <summary>The zone that is about to send the player somewhere, and when.</summary>
		public MapZone Leaving;
		public float LeavesAt;
		public int Round;
		public bool IsAwake;

		public void EnterPool()
		{
			Player = null;
			Zones.Clear();
			Vitals.Clear();
			Leaving = null;
			LeavesAt = 0f;
			Round = 0;
			IsAwake = false;
		}

		public void LeavePool()
		{
		}
	}

	private class Camp : Pool.IPooled
	{
		public MapZone Zone;
		public string Prefab;
		public readonly List<BaseEntity> Npcs = [];

		/// <summary>When the next ones come, of those that are missing.</summary>
		public readonly List<float> DueAt = [];

		public void EnterPool()
		{
			Zone = null;
			Prefab = null;
			Npcs.Clear();
			DueAt.Clear();
		}

		public void LeavePool()
		{
		}
	}

	private readonly Dictionary<ulong, Visitor> _visitors = [];
	private readonly List<MapZone> _found = [];
	private readonly List<Visitor> _gone = [];
	private readonly List<(MapZone Zone, MapMarker Marker)> _markers = [];
	private readonly List<Camp> _camps = [];
	private readonly HashSet<(MapZone Zone, string Prefab)> _unknown = [];
	private static readonly Translate.Phrase _message = new(string.Empty, string.Empty);
	private int _step;
	private int _round;
	private bool _areMarkersDue;
	private bool _isBusy;
	private bool _isOutdated;
	private bool _isClosed;

	private void Awake()
	{
		Action checkPlayers = CheckPlayers;
		Action checkNpcs = CheckNpcs;
		InvokeRepeating(() => Run(checkPlayers), 0.1f, 0.1f);
		InvokeRepeating(() => Run(checkNpcs), 5f, 5f);
		InvokeRepeating(SendMarkers, 60f, 60f);
	}

	/// <summary>Hooks may change zones while the lists here are being gone through. That is caught up on right after.</summary>
	private void Run(Action action)
	{
		_isBusy = true;

		try
		{
			action?.Invoke();

			while (_isOutdated && !_isClosed)
			{
				_isOutdated = false;
				UpdateZones();
			}
		}
		finally
		{
			_isBusy = false;
		}
	}

	internal void OnZonesChanged()
	{
		_isOutdated = true;

		if (!_isBusy)
		{
			Run(null);
		}
	}

	/// <summary>Only what changed is made anew, so that a plugin with a zone of its own doesn't send all the NPCs away.</summary>
	private void UpdateZones()
	{
		using var zones = Pool.Get<PooledList<MapZone>>();
		zones.AddRange(MapZones.List);

		LeaveZones(zones);

		foreach (var (_, marker) in _markers)
		{
			Kill(marker);
		}

		_markers.Clear();

		for (var i = _camps.Count - 1; i >= 0; i--)
		{
			var camp = _camps[i];

			if (zones.Contains(camp.Zone) && camp.Zone.Npcs?.Prefab == camp.Prefab)
			{
				continue;
			}

			_camps.RemoveAt(i);
			Remove(camp);
		}

		foreach (var zone in zones)
		{
			AddMarkers(zone);

			if (zone.Npcs is { Count: > 0 } npcs && !HasCamp(zone))
			{
				AddCamp(zone, npcs);
			}
		}
	}

	private bool HasCamp(MapZone zone)
	{
		foreach (var camp in _camps)
		{
			if (camp.Zone == zone)
			{
				return true;
			}
		}

		return false;
	}

	private static void Remove(Camp camp)
	{
		foreach (var npc in camp.Npcs)
		{
			Kill(npc);
		}

		Pool.Free(ref camp);
	}

	/// <summary>Takes players out of every zone, except for some.</summary>
	private void LeaveZones(List<MapZone> except)
	{
		using var visitors = Pool.Get<PooledList<Visitor>>();

		foreach (var visitor in _visitors.Values)
		{
			visitors.Add(visitor);
		}

		foreach (var visitor in visitors)
		{
			for (var i = visitor.Zones.Count - 1; i >= 0; i--)
			{
				if (except == null || !except.Contains(visitor.Zones[i]))
				{
					Leave(visitor, visitor.Zones[i]);
				}
			}
		}
	}

	private void OnDestroy()
	{
		Clear();
	}

	/// <summary>Everybody leaves, and what the zones brought goes away.</summary>
	internal void Clear()
	{
		_isClosed = true;

		if (_isBusy)
		{
			// OnDestroy does it at the end of the frame.
			return;
		}

		LeaveZones(null);

		foreach (var (_, marker) in _markers)
		{
			Kill(marker);
		}

		foreach (var camp in _camps)
		{
			Remove(camp);
		}

		foreach (var visitor in _visitors.Values)
		{
			Pool.Free(visitor);
		}

		_visitors.Clear();
		_markers.Clear();
		_camps.Clear();
		CancelInvoke();
	}

	private static void Kill(BaseEntity entity)
	{
		if (entity != null && !entity.IsDestroyed && !Rust.Application.isQuitting)
		{
			entity.Kill();
		}
	}

	internal void GetOf(BasePlayer player, List<MapZone> zones)
	{
		if (player != null && _visitors.TryGetValue(player.userID, out var visitor))
		{
			zones.AddRange(visitor.Zones);
		}
	}

	internal void GetPlayers(MapZone zone, List<BasePlayer> players)
	{
		foreach (var visitor in _visitors.Values)
		{
			if (visitor.Player != null && visitor.Zones.Contains(zone))
			{
				players.Add(visitor.Player);
			}
		}
	}

	#region Players

	private void CheckPlayers()
	{
		var players = BasePlayer.activePlayerList;

		for (var i = _step; i < players.Count; i += Steps)
		{
			if (players[i] is { } player && player.IsValid())
			{
				Check(player);
			}
		}

		if (++_step < Steps)
		{
			return;
		}

		_step = 0;
		_round++;

		if (_areMarkersDue)
		{
			_areMarkersDue = false;
			SendMarkers();
		}

		// Those who disconnected.
		foreach (var visitor in _visitors.Values)
		{
			if (visitor.Round < _round - 2)
			{
				_gone.Add(visitor);
			}
		}

		foreach (var visitor in _gone)
		{
			_visitors.Remove(visitor.Player.userID);

			for (var i = visitor.Zones.Count - 1; i >= 0; i--)
			{
				Leave(visitor, visitor.Zones[i]);
			}

			Pool.Free(visitor);
		}

		_gone.Clear();
	}

	private void Check(BasePlayer player)
	{
		if (!_visitors.TryGetValue(player.userID, out var visitor))
		{
			_visitors[player.userID] = visitor = Pool.Get<Visitor>();
		}

		visitor.Player = player;
		visitor.Round = _round;

		// Whoever just joined doesn't see anything yet.
		if (player.IsReceivingSnapshot || (player.IsSleeping() && player.IsAlive()))
		{
			return;
		}

		if (!visitor.IsAwake)
		{
			// The circles on the map aren't part of what the server sends players as they join.
			visitor.IsAwake = _areMarkersDue = true;
		}

		_found.Clear();

		if (player.IsAlive() && !player.IsSpectating())
		{
			MapZones.GetAt(player.transform.position, _found);
		}

		for (var i = visitor.Zones.Count - 1; i >= 0; i--)
		{
			// A plugin may have taken some away since.
			if (i < visitor.Zones.Count && !_found.Contains(visitor.Zones[i]))
			{
				Leave(visitor, visitor.Zones[i]);
			}
		}

		foreach (var zone in _found)
		{
			if (!visitor.Zones.Contains(zone))
			{
				Enter(visitor, zone);
			}
		}

		if (visitor.Leaving != null && Engine.Time.realtimeSinceStartup >= visitor.LeavesAt)
		{
			Send(visitor);
		}
	}

	private void Enter(Visitor visitor, MapZone zone)
	{
		var player = visitor.Player;
		visitor.Zones.Add(zone);

		Tell(player, zone, zone.EnterMessage);

		if (zone.HasStatus && zone.Name.Length != 0)
		{
			var background = Color.Lerp(zone.Color, Color.black, 0.55f);
			background.a = 0.9f;
			var vital = CustomVitalManager.AddVital(player, CustomVitalManager.RentVitalInfo(
				backgroundColor: background, leftText: zone.Name, leftTextColor: Color.white, rightText: GetStatus(zone), rightTextColor: Color.white));
			visitor.Vitals.Add((zone, vital.id));
		}

		if (zone.Has(MapZoneRules.NoVehicles) && player.GetMountedVehicle() is { } vehicle && vehicle is not BaseHelicopter &&
			MapZones.IsStopped(player, player.transform.position, MapZoneRules.NoVehicles))
		{
			player.EnsureDismounted();
			ShowError(player, NoVehiclesPhrase);
		}

		if (!string.IsNullOrEmpty(zone.Target))
		{
			visitor.Leaving = zone;
			visitor.LeavesAt = Engine.Time.realtimeSinceStartup + zone.TargetSeconds;

			if (zone.TargetSeconds >= 1f && string.IsNullOrEmpty(zone.EnterMessage))
			{
				player.ShowToast(GameTip.Styles.Blue_Normal, TravelPhrase, false, zone.Target, Mathf.CeilToInt(zone.TargetSeconds).ToString());
			}
		}

		// OnMapZoneEnter
		HookCaller.CallStaticHook(3324599343, player, zone);
	}

	private static void Leave(Visitor visitor, MapZone zone)
	{
		visitor.Zones.Remove(zone);

		if (visitor.Leaving == zone)
		{
			visitor.Leaving = null;
		}

		for (var i = visitor.Vitals.Count - 1; i >= 0; i--)
		{
			if (visitor.Vitals[i].Zone == zone)
			{
				CustomVitalManager.RemoveVital(visitor.Player, visitor.Vitals[i].Vital);
				visitor.Vitals.RemoveAt(i);
			}
		}

		if (visitor.Player == null)
		{
			return;
		}

		if (visitor.Player.IsConnected && visitor.Player.IsAlive())
		{
			Tell(visitor.Player, zone, zone.LeaveMessage);
		}

		// OnMapZoneLeave
		HookCaller.CallStaticHook(611362580, visitor.Player, zone);
	}

	/// <summary>Takes a player to where the zone leads. Zones they arrive in don't send them on until they were out of them.</summary>
	private void Send(Visitor visitor)
	{
		var player = visitor.Player;
		var from = visitor.Leaving;

		if (MapZones.Find(from.Target) is not { } to || to == from)
		{
			visitor.Leaving = null;
			return;
		}

		// They have to get out by themselves first, and go on right after that.
		if (player.isMounted || player.IsWounded() || player.IsRestrained)
		{
			return;
		}

		visitor.Leaving = null;

		var position = GetArrival(to);
		player.EndLooting();
		player.SetParent(null, worldPositionStays: true, sendImmediate: true);
		player.Teleport(position);
		Check(player);
		visitor.Leaving = null;
	}

	/// <summary>The ground or the floor at the middle of a zone.</summary>
	private static Vector3 GetArrival(MapZone zone)
	{
		var position = zone.Position;

		if (Physics.Raycast(position + Vector3.up * 1.5f, Vector3.down, out var hit, 4f, Rust.Layers.Solid, QueryTriggerInteraction.Ignore))
		{
			position.y = hit.point.y;
		}

		return position + Vector3.up * 0.1f;
	}

	private static string GetStatus(MapZone zone)
	{
		return zone switch
		{
			_ when zone.Has(MapZoneRules.SafeZone) => "Safe zone",
			_ when zone.Has(MapZoneRules.NoPvp) => "No PvP",
			{ Radiation: > 0f } => "Radiation",
			_ when zone.Has(MapZoneRules.NoBuild) => "No building",
			_ => string.Empty
		};
	}

	private static void Tell(BasePlayer player, MapZone zone, string message)
	{
		if (string.IsNullOrEmpty(message))
		{
			return;
		}

		message = message.Replace("{player}", player.displayName).Replace("{zone}", zone.Name);
		_message.english = message;
		player.ShowToast(GameTip.Styles.Blue_Long, _message);
	}

	private static readonly Translate.Phrase TravelPhrase = new("carbon.zone.travel", "Stay here to get to {0} in {1} seconds.");
	internal static readonly Translate.Phrase NoBuildPhrase = new("carbon.zone.nobuild", "You can't build in this zone.");
	internal static readonly Translate.Phrase NoSleeperLootPhrase = new("carbon.zone.nosleeperloot", "You can't loot sleeping players in this zone.");
	internal static readonly Translate.Phrase NoVehiclesPhrase = new("carbon.zone.novehicles", "Vehicles aren't allowed in this zone.");

	internal static void ShowError(BasePlayer player, Translate.Phrase phrase)
	{
		player.ShowToast(GameTip.Styles.Error, phrase);
	}

	#endregion

	#region Markers

	private void AddMarkers(MapZone zone)
	{
		if (zone.Marker is MapZoneMarker.Name or MapZoneMarker.Both && Create<VendingMachineMapMarker>(NameMarkerPrefab, zone) is { } name)
		{
			name.markerShopName = zone.Name;
			name.Spawn();
			_markers.Add((zone, name));
		}

		if (zone.Marker is MapZoneMarker.Area or MapZoneMarker.Both && Create<MapMarkerGenericRadius>(AreaMarkerPrefab, zone) is { } area)
		{
			area.color1 = zone.Color;
			area.color2 = Color.black;
			area.alpha = 0.4f;
			area.radius = GetRadius(zone) / AreaMarkerUnit;
			area.Spawn();
			area.SendUpdate();
			_markers.Add((zone, area));
		}
	}

	private static T Create<T>(string prefab, MapZone zone) where T : MapMarker
	{
		var middle = zone.Shape == MapZoneShape.Outline ? new Vector3(zone.Area.center.x, zone.Position.y, zone.Area.center.y) : zone.Position;

		if (GameManager.server.CreateEntity(prefab, middle) is not T marker)
		{
			return null;
		}

		// The next start makes new ones.
		marker.EnableSaving(false);
		return marker;
	}

	/// <summary>A circle that covers as much ground as the zone.</summary>
	private static float GetRadius(MapZone zone)
	{
		switch (zone.Shape)
		{
			case MapZoneShape.Sphere:
				return zone.Radius;

			case MapZoneShape.Box:
				return Mathf.Sqrt(zone.Size.x * zone.Size.y / Mathf.PI);

			default:
				var area = 0f;

				for (int i = 0, last = zone.Outline.Length - 1; i < zone.Outline.Length; last = i++)
				{
					area += zone.Outline[last].x * zone.Outline[i].y - zone.Outline[i].x * zone.Outline[last].y;
				}

				return Mathf.Sqrt(Mathf.Abs(area) / 2f / Mathf.PI);
		}
	}

	private void SendMarkers()
	{
		foreach (var (_, marker) in _markers)
		{
			if (marker is MapMarkerGenericRadius area && !area.IsDestroyed)
			{
				area.SendUpdate();
			}
		}
	}

	#endregion

	#region NPCs

	private void AddCamp(MapZone zone, MapZoneNpcs npcs)
	{
		if (string.IsNullOrEmpty(npcs.Prefab) || GameManager.server.FindPrefab(npcs.Prefab) is not { } prefab ||
			prefab.GetComponent<BaseCombatEntity>() is not { IsNpc: true })
		{
			if (_unknown.Add((zone, npcs.Prefab)))
			{
				Logger.Warn($"The zone '{zone}' wants NPCs this version of Rust doesn't have: {npcs.Prefab}");
			}

			return;
		}

		var camp = Pool.Get<Camp>();
		camp.Zone = zone;
		camp.Prefab = npcs.Prefab;

		for (var i = 0; i < npcs.Count; i++)
		{
			camp.DueAt.Add(0f);
		}

		_camps.Add(camp);
	}

	private void CheckNpcs()
	{
		var now = Engine.Time.realtimeSinceStartup;

		foreach (var camp in _camps)
		{
			for (var i = camp.Npcs.Count - 1; i >= 0; i--)
			{
				if (camp.Npcs[i] is { IsDestroyed: false } npc && npc != null)
				{
					continue;
				}

				camp.Npcs.RemoveAt(i);

				if (camp.Zone.Npcs is { RespawnMinutes: > 0f } npcs)
				{
					camp.DueAt.Add(now + npcs.RespawnMinutes * 60f * Engine.Random.Range(0.9f, 1.1f));
				}
			}

			// One at a time, so that a large camp doesn't cost one frame a lot.
			for (var i = 0; i < camp.DueAt.Count; i++)
			{
				if (now < camp.DueAt[i])
				{
					continue;
				}

				if (TryFindGround(camp.Zone, out var position))
				{
					camp.DueAt.RemoveAt(i);
					Spawn(camp, position);
				}

				break;
			}
		}
	}

	private static void Spawn(Camp camp, Vector3 position)
	{
		if (GameManager.server.CreateEntity(camp.Prefab, position, Quaternion.Euler(0f, Engine.Random.Range(0f, 360f), 0f)) is not { } npc)
		{
			return;
		}

		// The next start sends new ones.
		npc.EnableSaving(false);
		npc.Spawn();
		camp.Npcs.Add(npc);
	}

	/// <summary>A place in the zone an NPC can walk on, with nobody around to see it appear. The next check tries again.</summary>
	private static bool TryFindGround(MapZone zone, out Vector3 position)
	{
		position = default;

		for (var i = 0; i < 8; i++)
		{
			var x = Engine.Random.Range(zone.Area.xMin, zone.Area.xMax);
			var z = Engine.Random.Range(zone.Area.yMin, zone.Area.yMax);
			var y = TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z));

			if (!RustNavMeshHelpers.SamplePosition(new Vector3(x, y, z), out var hit, 3f, RustNavMeshHelpers.AllAreas) ||
				hit.position.y < WaterSystem.OceanLevel || !zone.Contains(hit.position) || BaseNetworkable.HasCloseConnections(hit.position, NpcDistance))
			{
				continue;
			}

			position = hit.position;
			return true;
		}

		return false;
	}

	#endregion
}
