using Facepunch;
using Newtonsoft.Json;

namespace Carbon.Components;

/// <summary>
/// What a map holds besides what Rust reads: the cargo ship's route, Bradley patrols, connections between IO entities, loot,
/// shops, what comes back after it's gone, NPCs, zones, and options of entities. The Map Editor on Carbon's website writes it as JSON into the map file, as a map named <c>carbon</c>.
/// </summary>
public static partial class WorldExtras
{
	public const string MapName = "carbon";
	public const int Version = 3;

	/// <summary>The meters an entity may be from where the map has it. Rust moves some of them a little as they spawn.</summary>
	public static float EntityDistance = 1f;

	/// <summary>The pixels a picture on a sign may be wide or high, as many as the game takes from players.</summary>
	private const int MaxPictureSize = 1024;

	/// <summary>What the loaded map holds, null when it holds nothing for Carbon.</summary>
	public static MapData Data { get; private set; }

	/// <summary>Network IDs of the entities nothing can damage. Rust reuses entity objects, so those don't say which one it is.</summary>
	public static HashSet<ulong> Invincible { get; } = [];

	/// <summary>Network IDs of the entities players can't pick up or wire.</summary>
	public static HashSet<ulong> Locked { get; } = [];

	public static bool Has(HashSet<ulong> ids, BaseNetworkable entity)
	{
		return ids.Count != 0 && entity != null && entity.net != null && ids.Contains(entity.net.ID.Value);
	}

	private static bool _isSubscribed;

	/// <summary>The pictures of the map that a sign needed so far.</summary>
	private static byte[][] _pictures = [];

	/// <summary>Reads the map while Rust still has its file in memory, right before it's let go.</summary>
	public static void Read(WorldSerialization serialization)
	{
		var bytes = serialization?.GetMap(MapName)?.data;

		if (bytes == null || bytes.Length == 0)
		{
			return;
		}

		try
		{
			Data = JsonConvert.DeserializeObject<MapData>(System.Text.Encoding.UTF8.GetString(bytes));
		}
		catch (Exception ex)
		{
			Logger.Error("Couldn't read what the map holds for Carbon", ex);
			return;
		}

		if (Data == null)
		{
			return;
		}

		if (Data.Version > Version)
		{
			Logger.Warn("The map was made for a newer Carbon. Some of what it holds may not work until you update.");
		}

		_pictures = new byte[Data.Pictures?.Length ?? 0][];
		ApplyCargoPath();
		ReadPlaced(serialization);

		if (!_isSubscribed)
		{
			_isSubscribed = true;
			Community.Runtime.Events.Subscribe(CarbonEvent.OnServerInitialized, _ => Apply());
			Community.Runtime.Events.Subscribe(CarbonEvent.OnServerSave, _ => SaveState());
		}
	}

	/// <summary>Sets up what needs the map's entities, once they're all there.</summary>
	public static void Apply()
	{
		var data = Data;

		if (data == null || data.IsApplied)
		{
			return;
		}

		data.IsApplied = true;

		LoadState();

		var entities = FindEntities(data);
		var isNew = !World.LoadedFromSave;

		ApplyPlaced(entities);
		var optionCount = 0;
		var connectionCount = 0;

		// Options first: a power source has to be on before what it feeds gets connected.
		foreach (var options in data.Entities ?? [])
		{
			if (Find(entities, options.Entity) is { } entity && Try((entity, options, isNew), static x => ApplyOptions(x.entity, x.options, x.isNew), options.Entity.Prefab, options.Entity.Position.ToVector3()))
			{
				optionCount++;
			}
		}

		foreach (var connection in data.Connections ?? [])
		{
			if (Find(entities, connection.From) is IOEntity from && Find(entities, connection.To) is IOEntity to &&
				Try((from, to, connection), static x => Connect(x.from, x.to, x.connection), connection.From.Prefab, connection.From.Position.ToVector3()))
			{
				connectionCount++;
			}
		}

		foreach (var patrol in data.Bradley ?? [])
		{
			if (patrol.Nodes is { Length: > 1 })
			{
				Community.Runtime.RuntimeObject.AddComponent<BradleyPatrol>().Init(patrol);
			}
		}

		Pool.FreeUnmanaged(ref entities);
		StartRespawns();
		var zoneCount = MapZones.Load(data.Zones);

		Logger.Log($"Map extras: {data.Cargo?.Length ?? 0:n0} cargo ship points, {data.Bradley?.Length ?? 0:n0} Bradley patrols, " +
			$"{connectionCount:n0} of {data.Connections?.Length ?? 0:n0} connections, {optionCount:n0} of {data.Entities?.Length ?? 0:n0} entities, {_slots.Count:n0} that come back, {_spawnPoints.Count:n0} spawn points, {zoneCount:n0} of {data.Zones?.Length ?? 0:n0} zones");
	}

	/// <summary>Takes what the action needs separately, so that it doesn't have to be made anew each time.</summary>
	private static bool Try<T>(T state, Action<T> action, uint prefab, Vector3 position)
	{
		try
		{
			action(state);
			return true;
		}
		catch (Exception ex)
		{
			Logger.Error($"Couldn't set up {StringPool.Get(prefab)} at {position}", ex);
			return false;
		}
	}

	private static void ApplyCargoPath()
	{
		if (Data.Cargo is not { Length: > 2 } cargo || TerrainMeta.Path == null)
		{
			return;
		}

		// The ship goes through the list backwards. Points close to each other also let it leave the route near a harbor.
		using var points = Pool.Get<PooledList<Vector3>>();

		for (var i = cargo.Length - 1; i >= 0; i--)
		{
			points.Add(cargo[i].ToVector3());
		}

		var nodes = Divide(points, isLoop: true, distance: 60f);

		for (var i = 0; i < nodes.Count; i++)
		{
			nodes[i] = nodes[i].WithY(0f);
		}

		TerrainMeta.Path.OceanPatrolFar = nodes;
	}

	/// <summary>Adds points in between, so that none are further apart than the distance.</summary>
	public static List<Vector3> Divide(List<Vector3> points, bool isLoop, float distance)
	{
		var result = new List<Vector3>();

		for (var i = 0; i < points.Count; i++)
		{
			result.Add(points[i]);

			if (i == points.Count - 1 && !isLoop)
			{
				break;
			}

			var next = points[(i + 1) % points.Count];
			var steps = Mathf.CeilToInt(Vector3.Distance(points[i], next) / distance);

			for (var step = 1; step < steps; step++)
			{
				result.Add(Vector3.Lerp(points[i], next, (float)step / steps));
			}
		}

		return result;
	}

	private static int GetSquare(float value) => Mathf.FloorToInt(value / 4f);

	/// <summary>The entities the map's extras are about. They go by prefab and place, which also finds them after a restart.</summary>
	/// <returns>A dictionary of the pool, by the place of the entity in the map's list of prefabs.</returns>
	private static Dictionary<int, BaseEntity> FindEntities(MapData data)
	{
		// By prefab and place: a map can have thousands of the same thing.
		var wanted = Pool.Get<Dictionary<(uint, int, int), List<(int Index, Vector3 Position)>>>();

		foreach (var connection in data.Connections ?? [])
		{
			Want(wanted, connection.From);
			Want(wanted, connection.To);
		}

		foreach (var options in data.Entities ?? [])
		{
			Want(wanted, options.Entity);
		}

		foreach (var placed in _placed)
		{
			Want(wanted, placed.Index, placed.Prefab, placed.Position);
		}

		var found = Pool.Get<Dictionary<int, BaseEntity>>();

		if (wanted.Count != 0)
		{
			FindWanted(wanted, found);
		}

		foreach (var list in wanted.Values)
		{
			var places = list;
			Pool.FreeUnmanaged(ref places);
		}

		Pool.FreeUnmanaged(ref wanted);
		return found;
	}

	private static void Want(Dictionary<(uint, int, int), List<(int Index, Vector3 Position)>> wanted, EntityRef entity)
	{
		if (entity?.Position is { Length: 3 })
		{
			Want(wanted, entity.Index, entity.Prefab, entity.Position.ToVector3());
		}
	}

	private static void Want(Dictionary<(uint, int, int), List<(int Index, Vector3 Position)>> wanted, int index, uint prefab, Vector3 position)
	{
		var key = (prefab, GetSquare(position.x), GetSquare(position.z));

		if (!wanted.TryGetValue(key, out var list))
		{
			wanted[key] = list = Pool.Get<List<(int Index, Vector3 Position)>>();
		}

		list.Add((index, position));
	}

	private static void FindWanted(Dictionary<(uint, int, int), List<(int Index, Vector3 Position)>> wanted, Dictionary<int, BaseEntity> found)
	{
		var distances = Pool.Get<Dictionary<int, float>>();

		foreach (var networkable in BaseNetworkable.serverEntities)
		{
			if (networkable is not BaseEntity entity)
			{
				continue;
			}

			var position = entity.transform.position;

			for (var x = GetSquare(position.x - EntityDistance); x <= GetSquare(position.x + EntityDistance); x++)
			{
				for (var z = GetSquare(position.z - EntityDistance); z <= GetSquare(position.z + EntityDistance); z++)
				{
					if (!wanted.TryGetValue((entity.prefabID, x, z), out var list))
					{
						continue;
					}

					foreach (var (index, place) in list)
					{
						var distance = Vector3.Distance(position, place);

						if (distance <= EntityDistance && (!distances.TryGetValue(index, out var best) || distance < best))
						{
							distances[index] = distance;
							found[index] = entity;
						}
					}
				}
			}
		}

		Pool.FreeUnmanaged(ref distances);

		// What was saved knows better: a car isn't where the map has it anymore.
		foreach (var (index, id) in _state.Ids)
		{
			if (BaseNetworkable.serverEntities.Find(new NetworkableId(id)) is BaseEntity entity && _placedByIndex.TryGetValue(index, out var placed) &&
				placed.Prefab == entity.prefabID)
			{
				found[index] = entity;
			}
		}
	}

	private static BaseEntity Find(Dictionary<int, BaseEntity> entities, EntityRef reference)
	{
		if (reference != null && entities.TryGetValue(reference.Index, out var entity))
		{
			return entity;
		}

		// Destroyed since, most likely. Nothing to tell the owner about after a restart.
		if (reference is { Position.Length: 3 } && !World.LoadedFromSave)
		{
			Logger.Warn($"The map has something for {StringPool.Get(reference.Prefab)} at {reference.Position.ToVector3()}, but it isn't there");
		}

		return null;
	}

	/// <summary>Connects two entities, unless one of the two slots is taken already, by a player or from the save.</summary>
	public static void Connect(IOEntity from, IOEntity to, ConnectionData connection)
	{
		if (connection.Output < 0 || connection.Output >= MostOutputs || connection.Input < 0 || connection.Input >= to.inputs.Length)
		{
			throw new ArgumentException($"There's no output {connection.Output} or input {connection.Input}");
		}

		GrowOutputs(from, connection.Output + 1);

		var output = from.outputs[connection.Output];
		var input = to.inputs[connection.Input];

		if (output.type != input.type && output.type != IOEntity.IOType.Generic && input.type != IOEntity.IOType.Generic)
		{
			throw new ArgumentException($"{output.type} doesn't go into {input.type}");
		}

		if (output.connectedTo.Get(true) != null || input.connectedTo.Get(true) != null)
		{
			return;
		}

		// Lines run from the input back to the output, as seen from the entity with the output.
		using var points = Pool.Get<PooledList<Vector3>>();
		using var slack = Pool.Get<PooledList<float>>();
		points.Add(to.transform.TransformPoint(input.handlePosition));

		for (var i = (connection.Points?.Length ?? 0) - 1; i >= 0; i--)
		{
			points.Add(connection.Points[i].ToVector3());
		}

		points.Add(from.transform.TransformPoint(output.handlePosition));

		for (var i = 0; i < points.Count; i++)
		{
			points[i] = from.transform.InverseTransformPoint(points[i]);
			slack.Add(0f);
		}

		if (!Enum.TryParse<WireTool.WireColour>(connection.Color, out var color))
		{
			color = WireTool.WireColour.Gray;
		}

		from.ConnectTo(to, connection.Output, connection.Input, points, slack, [], color);
	}

	/// <summary>Keeps an entity from being damaged, decaying, falling apart and being picked up.</summary>
	public static void Protect(BaseEntity entity)
	{
		Invincible.Add(entity.net.ID.Value);

		if (entity is BaseCombatEntity combatEntity)
		{
			combatEntity.pickup.enabled = false;
		}
	}

	/// <summary>Makes an entity behave as the map wants it to.</summary>
	/// <param name="isNew">Whether it just came into being. Otherwise the save knows better about what players can change.</param>
	public static void ApplyOptions(BaseEntity entity, EntityData options, bool isNew)
	{
		// A door without a frame, or a wall without a floor, falls apart otherwise.
		if (entity is StabilityEntity stabilityEntity)
		{
			stabilityEntity.grounded = true;
		}

		if (options.Invincible is { } isInvincible)
		{
			if (isInvincible)
			{
				Invincible.Add(entity.net.ID.Value);
			}
			else
			{
				Invincible.Remove(entity.net.ID.Value);
			}
		}

		if (options.Locked)
		{
			Locked.Add(entity.net.ID.Value);

			if (entity is BaseCombatEntity combatEntity)
			{
				combatEntity.pickup.enabled = false;
			}
		}

		if (options.Powered && entity is IOEntity ioEntity)
		{
			for (var i = 0; i < ioEntity.inputs.Length; i++)
			{
				if (ioEntity.inputs[i].mainPowerSlot || ioEntity.inputs.Length == 1)
				{
					ioEntity.UpdateFromInput(999, i);
				}
			}
		}

		ApplyLoot(entity, options, isNew);
		ApplyShop(entity, options);
		ApplyDevice(entity, options.Device, isNew);

		// The save knows better from here on: players may have opened the door or changed its code since.
		if (!isNew)
		{
			return;
		}

		if (entity is BuildingBlock block)
		{
			ApplyBlock(block, options);
		}

		if (options.Health is > 0f && entity is BaseCombatEntity { IsNpc: false } target)
		{
			target.OverrideMaxHealth(options.Health.Value);
			target.SetHealth(options.Health.Value);
		}

		if (ulong.TryParse(options.Skin, out var skin) && skin != entity.skinID)
		{
			entity.skinID = skin;
			entity.SendNetworkUpdate();
		}

		if (options.On is { } isOn)
		{
			switch (entity)
			{
				case Door door:
					door.SetOpen(isOn, suppressBlockageChecks: true);
					break;

				case ElectricSwitch electricSwitch:
					electricSwitch.SetSwitch(isOn);
					break;

				default:
					entity.SetFlagLocal(BaseEntity.Flags.On, isOn);
					entity.SendNetworkUpdate();
					break;
			}
		}

		if (!string.IsNullOrEmpty(options.Code))
		{
			AddCodeLock(entity, options.Code);
		}

		if (options.Pictures != null)
		{
			ApplyPictures(entity, options);
		}
	}

	/// <summary>Paints a sign or picture frame. The game keeps the pictures with the save, like those players make.</summary>
	private static void ApplyPictures(BaseEntity entity, EntityData options)
	{
		if (entity is not ISignage { FileType: FileStorage.Type.png } sign)
		{
			return;
		}

		var hasPicture = false;

		for (var i = 0; i < options.Pictures.Length && i < sign.TextureCount; i++)
		{
			if (GetPicture(options.Pictures[i]) is not { } bytes)
			{
				continue;
			}

			if (!ImageProcessing.IsValidPNG(bytes, MaxPictureSize))
			{
				Logger.Warn($"A picture the map has for {entity.ShortPrefabName} isn't a PNG of up to {MaxPictureSize} pixels");
				continue;
			}

			FileStorage.server.Store(sign.NetworkID, (uint)i, FileStorage.Type.png, bytes);
			hasPicture = true;
		}

		if (!hasPicture)
		{
			return;
		}

		// Without an owner only admins can paint over it.
		if (options.Locked)
		{
			entity.SetFlagLocal(BaseEntity.Flags.Locked, true);
		}

		sign.RefreshFileCrcs();
	}

	/// <summary>Several signs can show the same one. The text of it isn't needed anymore afterwards.</summary>
	private static byte[] GetPicture(int index)
	{
		if (index < 0 || index >= _pictures.Length)
		{
			return null;
		}

		if (_pictures[index] == null && Data.Pictures[index] is { Length: > 0 } text)
		{
			_pictures[index] = Convert.FromBase64String(text);
			Data.Pictures[index] = null;
		}

		return _pictures[index];
	}

	/// <summary>Puts a locked code lock on an entity that takes locks and has none.</summary>
	public static void AddCodeLock(BaseEntity entity, string code)
	{
		if (!entity.HasSlot(BaseEntity.Slot.Lock) || entity.GetSlot(BaseEntity.Slot.Lock) != null)
		{
			return;
		}

		if (GameManager.server.CreateEntity("assets/prefabs/locks/keypad/lock.code.prefab") is not CodeLock codeLock)
		{
			return;
		}

		codeLock.SetParent(entity, entity.GetSlotAnchorName(BaseEntity.Slot.Lock));
		codeLock.Spawn();
		codeLock.code = code;
		codeLock.hasCode = true;
		entity.SetSlot(BaseEntity.Slot.Lock, codeLock);
		codeLock.SetFlagLocal(BaseEntity.Flags.Locked, true);
		codeLock.SendNetworkUpdate();

		if (Has(Invincible, entity))
		{
			Invincible.Add(codeLock.net.ID.Value);
		}
	}

	private static Vector3[] ToVectors(this float[][] values)
	{
		var result = new Vector3[values.Length];

		for (var i = 0; i < values.Length; i++)
		{
			result[i] = values[i].ToVector3();
		}

		return result;
	}

	private static Vector3 ToVector3(this float[] value)
	{
		return value is { Length: 3 } ? new Vector3(value[0], value[1], value[2]) : Vector3.zero;
	}

	/// <summary>Keeps a Bradley on a route from the map and sends the next one after it's destroyed.</summary>
	public class BradleyPatrol : FacepunchBehaviour
	{
		private const string Prefab = "assets/prefabs/npc/m2bradley/bradleyapc.prefab";

		public BradleyData Route { get; private set; }

		/// <summary>The one driving right now.</summary>
		public BradleyAPC Bradley { get; private set; }

		private RuntimePath _path;
		private bool _isWaiting;

		public void Init(BradleyData route)
		{
			Route = route;

			using var points = Pool.Get<PooledList<Vector3>>();

			foreach (var node in route.Nodes)
			{
				points.Add(node.ToVector3());
			}

			var places = Divide(points, route.Loop, distance: 10f);
			var nodes = new IAIPathNode[places.Count];

			for (var i = 0; i < nodes.Length; i++)
			{
				nodes[i] = new RuntimePathNode(places[i]);
			}

			for (var i = 0; i < nodes.Length; i++)
			{
				if (i == nodes.Length - 1 && !route.Loop)
				{
					break;
				}

				var next = nodes[(i + 1) % nodes.Length];
				nodes[i].AddLink(next);
				next.AddLink(nodes[i]);
			}

			_path = new RuntimePath { Nodes = nodes };

			foreach (var point in points)
			{
				_path.AddInterestNode(new InterestNode { Position = point });
			}

			SpawnBradley();
			InvokeRepeating(Check, 5f, 5f);
		}

		private void Check()
		{
			if (_isWaiting || (Bradley != null && Bradley.IsAlive()))
			{
				return;
			}

			_isWaiting = true;

			var minutes = Route.RespawnMinutes > 0f
				? Route.RespawnMinutes
				: ConVar.Bradley.respawnDelayMinutes + Engine.Random.Range(-ConVar.Bradley.respawnDelayVariance, ConVar.Bradley.respawnDelayVariance);

			Invoke(SpawnBradley, minutes * 60f);
		}

		public void SpawnBradley()
		{
			_isWaiting = false;

			if (!ConVar.Bradley.enabled || (Bradley != null && Bradley.IsAlive()))
			{
				return;
			}

			var points = _path.InterestNodes;
			var position = points[Engine.Random.Range(0, points.Length)].Position;

			if (GameManager.server.CreateEntity(Prefab, position) is not BradleyAPC bradley)
			{
				return;
			}

			// The next start sends a new one, so this one mustn't come back from the save as well.
			bradley.EnableSaving(false);
			bradley.RoadSpawned = false;
			bradley.Spawn();
			bradley.InstallPatrolPath(_path);
			Bradley = bradley;
		}
	}

	private class InterestNode : IAIPathInterestNode
	{
		public Vector3 Position { get; set; }
		public float NextVisitTime { get; set; }
	}

	public class MapData
	{
		[JsonProperty("version")] public int Version { get; set; }
		[JsonProperty("cargo")] public float[][] Cargo { get; set; }
		[JsonProperty("bradley")] public BradleyData[] Bradley { get; set; }
		[JsonProperty("connections")] public ConnectionData[] Connections { get; set; }
		[JsonProperty("entities")] public EntityData[] Entities { get; set; }
		[JsonProperty("rules")] public RulesData Rules { get; set; }
		[JsonProperty("loot")] public LootData[] Loot { get; set; }
		[JsonProperty("shops")] public ShopData[] Shops { get; set; }
		[JsonProperty("npcs")] public NpcData[] Npcs { get; set; }
		[JsonProperty("routes")] public RouteData[] Routes { get; set; }
		[JsonProperty("zones")] public MapZone[] Zones { get; set; }

		/// <summary>PNG files in Base64, each only once however many signs show it.</summary>
		[JsonProperty("pictures")] public string[] Pictures { get; set; }

		/// <summary>Places in the map's list of prefabs of what was scaled on purpose. Others may have a scale that players never saw.</summary>
		[JsonProperty("scaled")] public int[] Scaled { get; set; }
		[JsonIgnore] internal bool IsApplied { get; set; }
	}

	public class BradleyData
	{
		[JsonProperty("name")] public string Name { get; set; }
		[JsonProperty("loop")] public bool Loop { get; set; }
		[JsonProperty("respawnMinutes")] public float RespawnMinutes { get; set; }
		[JsonProperty("nodes")] public float[][] Nodes { get; set; }
	}

	public class ConnectionData
	{
		[JsonProperty("from")] public EntityRef From { get; set; }
		[JsonProperty("output")] public int Output { get; set; }
		[JsonProperty("to")] public EntityRef To { get; set; }
		[JsonProperty("input")] public int Input { get; set; }
		[JsonProperty("color")] public string Color { get; set; }
		[JsonProperty("points")] public float[][] Points { get; set; }
	}

	public class EntityData
	{
		[JsonProperty("entity")] public EntityRef Entity { get; set; }
		[JsonProperty("invincible")] public bool? Invincible { get; set; }
		[JsonProperty("locked")] public bool Locked { get; set; }
		[JsonProperty("on")] public bool? On { get; set; }
		[JsonProperty("powered")] public bool Powered { get; set; }
		[JsonProperty("code")] public string Code { get; set; }
		[JsonProperty("skin")] public string Skin { get; set; }

		/// <summary>The minutes until it's back after it's gone. 0 is never, null leaves it to the rules of the map.</summary>
		[JsonProperty("respawnMinutes")] public float? RespawnMinutes { get; set; }

		/// <summary>The name of the loot that goes into it.</summary>
		[JsonProperty("loot")] public string Loot { get; set; }

		/// <summary>The name of the shop it is.</summary>
		[JsonProperty("shop")] public string Shop { get; set; }

		/// <summary>How much damage it takes, null for as much as the game has it. NPCs have theirs from their settings.</summary>
		[JsonProperty("health")] public float? Health { get; set; }

		/// <summary>The name of the settings an NPC has.</summary>
		[JsonProperty("npc")] public string Npc { get; set; }

		/// <summary>The name of the route an NPC walks.</summary>
		[JsonProperty("route")] public string Route { get; set; }

		/// <summary>Settings only some devices have, null when they're as the game has them.</summary>
		[JsonProperty("device")] public DeviceData Device { get; set; }

		/// <summary>Which of the map's pictures a sign shows, by their place in the list. -1 is none. Neon signs have several.</summary>
		[JsonProperty("pictures")] public int[] Pictures { get; set; }
	}

	/// <summary>Points at an entity of the map.</summary>
	public class EntityRef
	{
		/// <summary>Its place in the map's list of prefabs.</summary>
		[JsonProperty("index")] public int Index { get; set; }
		[JsonProperty("prefab")] public uint Prefab { get; set; }
		[JsonProperty("position")] public float[] Position { get; set; }
	}
}
