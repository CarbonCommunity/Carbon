using Facepunch;
using Newtonsoft.Json;
using Rust.Ai.Gen2;

namespace Carbon.Components;

/// <summary>What was put on the map by hand: it comes back after it's gone, holds the loot it should and doesn't fall apart.</summary>
public static partial class WorldExtras
{
	private const string SpawnPointPrefab = "assets/bundled/prefabs/modding/volumes_and_triggers/spawn_point.prefab";
	private const string ExcavatorPrefab = "assets/bundled/prefabs/autospawn/monument/large/excavator_1.prefab";
	private const int BlueprintId = -996920608;

	/// <summary>How far a spawner can be from the middle of the prefab it's in.</summary>
	private const float SpawnerDistance = 8f;

	private static readonly List<Placed> _placed = [];
	private static readonly Dictionary<int, Placed> _placedByIndex = [];
	private static readonly List<Slot> _slots = [];
	private static readonly List<(Vector3 Position, Quaternion Rotation)> _spawnPoints = [];
	private static readonly List<(Vector3 Position, float Yaw)> _excavators = [];
	private static readonly List<Vector3> _spawners = [];
	private static readonly Dictionary<ulong, LootData> _loot = [];
	private static readonly List<Refill> _refills = [];
	private static readonly Dictionary<string, NPCVendingOrder> _orders = [];
	private static StateData _state = new();

	/// <summary>Everything the map has an entity for.</summary>
	public static IReadOnlyList<Placed> PlacedEntities => _placed;

	public enum PlacedKind
	{
		/// <summary>Doors, switches, furniture and the like, which are there to stay.</summary>
		Fixture,
		Loot,
		Resource,
		JunkPile,
		Npc,
		Vehicle
	}

	public class Placed
	{
		/// <summary>Its place in the map's list of prefabs.</summary>
		public int Index { get; set; }
		public uint Prefab { get; set; }
		public string Path { get; set; }
		public Vector3 Position { get; set; }
		public Quaternion Rotation { get; set; }
		public Vector3 Scale { get; set; }

		/// <summary>Whether players see it at its scale. Rust shows them everything at full size.</summary>
		public bool IsScaled { get; set; }
		public PlacedKind Kind { get; set; }
		public EntityData Options { get; set; }
	}

	/// <summary>A place of the map something comes back to.</summary>
	private class Slot
	{
		public Placed Placed;
		public ulong Id;
		public float Minutes;

		/// <summary>When the next one comes, 0 as long as there is one.</summary>
		public float DueAt;
	}

	private struct Refill
	{
		public ulong Id;
		public LootData Loot;
		public float DueAt;
	}

	/// <summary>Reads what is placed on the map while its file is still in memory.</summary>
	private static void ReadPlaced(WorldSerialization serialization)
	{
		_placed.Clear();
		_placedByIndex.Clear();
		_spawnPoints.Clear();
		_excavators.Clear();
		_spawners.Clear();
		_cardReaders.Clear();

		if (Data.Rules == null || serialization.world?.prefabs == null)
		{
			return;
		}

		var spawnPointId = StringPool.Get(SpawnPointPrefab);
		var excavatorId = StringPool.Get(ExcavatorPrefab);
		var kinds = Pool.Get<Dictionary<uint, PlacedKind?>>();
		var spawners = Pool.Get<Dictionary<uint, bool>>();
		var options = Pool.Get<Dictionary<int, EntityData>>();
		using var scaled = Pool.Get<PooledHashSet<int>>();
		scaled.UnionWith(Data.Scaled ?? []);

		foreach (var entity in Data.Entities ?? [])
		{
			if (entity.Entity != null)
			{
				options[entity.Entity.Index] = entity;
			}
		}

		for (var i = 0; i < serialization.world.prefabs.Count; i++)
		{
			var prefab = serialization.world.prefabs[i];
			Vector3 position = prefab.position;
			Quaternion rotation = prefab.rotation;

			if (prefab.id == spawnPointId)
			{
				_spawnPoints.Add((position, rotation));
				continue;
			}

			if (prefab.id == excavatorId)
			{
				_excavators.Add((position, rotation.eulerAngles.y));
				continue;
			}

			if (!kinds.TryGetValue(prefab.id, out var kind))
			{
				kinds[prefab.id] = kind = GetKind(prefab.id);
			}

			if (kind is not { } known)
			{
				if (!spawners.TryGetValue(prefab.id, out var isSpawner))
				{
					spawners[prefab.id] = isSpawner = IsSpawner(prefab.id);
				}

				if (isSpawner)
				{
					_spawners.Add(position);
				}

				continue;
			}

			options.TryGetValue(i, out var own);
			var placed = new Placed
			{
				Index = i,
				Prefab = prefab.id,
				Path = StringPool.Get(prefab.id),
				Position = position,
				Rotation = rotation,
				Scale = prefab.scale,
				IsScaled = scaled.Contains(i),
				Kind = known,
				Options = own
			};
			_placed.Add(placed);
			_placedByIndex[i] = placed;
		}

		Pool.FreeUnmanaged(ref kinds);
		Pool.FreeUnmanaged(ref spawners);
		Pool.FreeUnmanaged(ref options);
	}

	/// <summary>Whether a prefab is there to spawn things, like the desks with keycards. Monuments look after theirs themselves.</summary>
	private static bool IsSpawner(uint prefab)
	{
		var path = StringPool.Get(prefab);
		return !string.IsNullOrEmpty(path) && !path.Contains("/autospawn/") && GameManager.server.FindPrefab(path) is { } gameObject &&
			gameObject.GetComponentInChildren<SpawnGroup>(true) != null;
	}

	/// <summary>Rust doesn't save what these spawned, and after a restart they'd stay empty until their time is up.</summary>
	private static void FillSpawners(SpawnHandler handler)
	{
		if (!World.LoadedFromSave || _spawners.Count == 0)
		{
			return;
		}

		using var groups = Pool.Get<PooledList<SpawnGroup>>();

		foreach (var spawner in handler.SpawnGroups)
		{
			if (spawner is SpawnGroup { shouldBlockSpawnedEntitySaving: true, currentPopulation: 0 } group && IsNearSpawner(group.transform.position))
			{
				groups.Add(group);
			}
		}

		foreach (var group in groups)
		{
			group.SpawnInitial();
		}
	}

	private static bool IsNearSpawner(Vector3 position)
	{
		foreach (var spawner in _spawners)
		{
			if (Vector3.Distance(spawner, position) < SpawnerDistance)
			{
				return true;
			}
		}

		return false;
	}

	private static PlacedKind? GetKind(uint prefab)
	{
		var path = StringPool.Get(prefab);

		if (string.IsNullOrEmpty(path) || GameManager.server.FindPrefab(path) is not { } gameObject || gameObject.GetComponent<BaseEntity>() is not { } entity)
		{
			return null;
		}

		return GetKind(entity);
	}

	public static PlacedKind GetKind(BaseEntity entity)
	{
		return entity switch
		{
			LootContainer => PlacedKind.Loot,
			ResourceEntity or CollectibleEntity => PlacedKind.Resource,
			JunkPile => PlacedKind.JunkPile,
			// Rust makes these out of vehicles, but nobody drives away with them.
			BaseArcadeMachine or BaseCardGameEntity or BaseVehicleModule or Roundabout => PlacedKind.Fixture,
			BaseVehicle => PlacedKind.Vehicle,
			BaseCombatEntity { IsNpc: true } => PlacedKind.Npc,
			_ => PlacedKind.Fixture
		};
	}

	/// <summary>Minutes until something is back after it's gone, 0 when it's gone for good.</summary>
	private static float GetRespawnMinutes(Placed placed)
	{
		if (placed.Options?.RespawnMinutes is { } own)
		{
			return own;
		}

		if (FindLoot(placed.Options?.Loot) is { RefreshMinutes: > 0f } loot)
		{
			return loot.RefreshMinutes;
		}

		var rules = Data.Rules;

		return placed.Kind switch
		{
			PlacedKind.Loot => rules.LootMinutes,
			PlacedKind.Resource => rules.ResourceMinutes,
			PlacedKind.JunkPile => rules.JunkPileMinutes,
			PlacedKind.Npc => rules.NpcMinutes,
			PlacedKind.Vehicle => rules.VehicleMinutes,
			_ => 0f
		};
	}

	private static void ApplyPlaced(Dictionary<int, BaseEntity> entities)
	{
		_slots.Clear();

		foreach (var placed in _placed)
		{
			entities.TryGetValue(placed.Index, out var entity);

			var minutes = GetRespawnMinutes(placed);

			var isOwnNpc = IsOwnNpc(placed);

			if (entity != null && placed.Kind == PlacedKind.Npc && (minutes > 0f || isOwnNpc))
			{
				// It came with the map, before there was anything to walk on. A new one finds its way.
				entity.Kill();
				entity = null;
			}

			if (entity != null)
			{
				Try((placed, entity), static x => SetUp(x.placed, x.entity), placed.Prefab, placed.Position);
			}

			if (minutes <= 0f && (!isOwnNpc || World.LoadedFromSave))
			{
				continue;
			}

			var slot = new Slot { Placed = placed, Minutes = minutes, Id = entity != null ? entity.net.ID.Value : 0 };

			if (entity == null)
			{
				// NPCs aren't in the save, so there is one from the start again.
				slot.DueAt = Engine.Time.realtimeSinceStartup + (placed.Kind == PlacedKind.Npc ? 1f :
					_state.Due.TryGetValue(placed.Index, out var seconds) ? seconds : GetDelay(minutes));
			}

			_slots.Add(slot);
		}

		// Rust brings some of these back itself, at the same rate for all of them. Two would end up in one place.
		if (SingletonComponent<SpawnHandler>.Instance is { } handler)
		{
			FillSpawners(handler);

			using var places = Pool.Get<PooledHashSet<(uint, Vector3)>>();

			foreach (var placed in _placed)
			{
				if (placed.Kind != PlacedKind.Fixture)
				{
					places.Add((placed.Prefab, placed.Position));
				}
			}

			for (var i = handler.SpawnIndividuals.Count - 1; i >= 0; i--)
			{
				if (places.Contains((handler.SpawnIndividuals[i].PrefabID, handler.SpawnIndividuals[i].Position)))
				{
					handler.SpawnIndividuals.RemoveAt(i);
				}
			}
		}

		if (_excavators.Count == 0)
		{
			return;
		}

		foreach (var networkable in BaseNetworkable.serverEntities)
		{
			if (networkable is not ExcavatorArm arm)
			{
				continue;
			}

			// It swings between two directions of the world, also when the rest of the monument is turned.
			foreach (var (position, yaw) in _excavators)
			{
				if (Vector3Ex.Distance2D(position, arm.transform.position) < 150f)
				{
					arm.yaw1 += yaw;
					arm.yaw2 += yaw;
					break;
				}
			}
		}
	}

	/// <summary>Follows the rules of the map for an entity that is there, whether from the start or because it came back.</summary>
	private static void SetUp(Placed placed, BaseEntity entity)
	{
		if (placed.Kind == PlacedKind.Fixture && Data.Rules.Protect)
		{
			Protect(entity);
		}

		if (placed.Kind == PlacedKind.Npc)
		{
			// It walks away from its place, and the next start wouldn't know that it's this one.
			entity.EnableSaving(false);
		}

		// One from the save that has a scale already keeps it.
		if (placed.IsScaled && !entity.networkEntityScale)
		{
			entity.transform.localScale = placed.Scale;
			entity.networkEntityScale = true;
			entity.SendNetworkUpdate();
		}

		if (entity is StabilityEntity stabilityEntity)
		{
			stabilityEntity.grounded = true;
		}

		if (entity is CardReader cardReader)
		{
			_cardReaders.Add(cardReader.net.ID.Value);

			// Somebody had it open when the server went down.
			if (cardReader.IsOn())
			{
				CloseReader(cardReader);
			}
		}
	}

	/// <summary>A little earlier or later each time, so that nobody can stand there with a watch.</summary>
	private static float GetDelay(float minutes) => minutes * 60f * Engine.Random.Range(0.9f, 1.1f);

	private static void StartRespawns()
	{
		if (_slots.Count != 0 || _refills.Count != 0 || _turrets.Count != 0)
		{
			Community.Runtime.RuntimeObject.AddComponent<Respawner>().InvokeRepeating(nameof(Respawner.Check), 5f, 5f);
		}
	}

	public class Respawner : FacepunchBehaviour
	{
		public void Check()
		{
			var now = Engine.Time.realtimeSinceStartup;

			foreach (var slot in _slots)
			{
				if (slot.DueAt == 0f)
				{
					if (BaseNetworkable.serverEntities.Find(new NetworkableId(slot.Id)) == null)
					{
						slot.DueAt = slot.Minutes > 0f ? now + GetDelay(slot.Minutes) : float.MaxValue;
					}
				}
				else if (now >= slot.DueAt && Try(slot, static x => Respawn(x), slot.Placed.Prefab, slot.Placed.Position) && slot.DueAt != 0f)
				{
					// Something is in the way.
					slot.DueAt = now + 30f;
				}
			}

			FillTurrets();

			for (var i = _refills.Count - 1; i >= 0; i--)
			{
				var refill = _refills[i];

				if (now < refill.DueAt)
				{
					continue;
				}

				if (BaseNetworkable.serverEntities.Find(new NetworkableId(refill.Id)) is not StorageContainer container)
				{
					_refills.RemoveAt(i);
					continue;
				}

				refill.DueAt = now + GetDelay(refill.Loot.RefreshMinutes);
				_refills[i] = refill;

				if (!container.IsOpen())
				{
					Fill(container.inventory, refill.Loot);
				}
			}
		}
	}

	private static void Respawn(Slot slot)
	{
		var placed = slot.Placed;

		if (!HasSpace(placed))
		{
			return;
		}

		// Whatever goes wrong from here would go wrong again right away.
		slot.DueAt = slot.Minutes > 0f ? Engine.Time.realtimeSinceStartup + GetDelay(slot.Minutes) : float.MaxValue;

		var position = placed.Position;

		if (placed.Kind == PlacedKind.Npc && RustNavMeshHelpers.SamplePosition(position, out var hit, 3f, RustNavMeshHelpers.AllAreas))
		{
			position = hit.position;
		}

		if (GameManager.server.CreateEntity(placed.Path, position, placed.Rotation) is not { } entity)
		{
			return;
		}

		if (placed.Scale != Vector3.one)
		{
			entity.transform.localScale = placed.Scale;
			entity.networkEntityScale = placed.IsScaled;
		}

		if (IsOwnNpc(placed))
		{
			PrepareNpc(entity, FindNpc(placed.Options.Npc), FindRoute(placed.Options.Route));
		}

		entity.Spawn();
		slot.Id = entity.net.ID.Value;
		slot.DueAt = 0f;
		SetUp(placed, entity);

		if (IsOwnNpc(placed))
		{
			FollowNpc(placed, entity);
		}

		if (placed.Options != null)
		{
			ApplyOptions(entity, placed.Options, isNew: true);
		}
	}

	/// <summary>Nothing appears in somebody's face or inside of what players built.</summary>
	private static bool HasSpace(Placed placed)
	{
		if (BaseNetworkable.HasCloseConnections(placed.Position, placed.Kind is PlacedKind.Npc or PlacedKind.Vehicle ? 12f : 2f))
		{
			return false;
		}

		using var entities = Pool.Get<PooledList<DecayEntity>>();
		Vis.Entities(placed.Position, 1.5f, entities);

		foreach (var entity in entities)
		{
			if (entity.OwnerID != 0)
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>Whether an entity stays although Rust finds nothing below it.</summary>
	public static bool IsHeldUp(BaseEntity entity)
	{
		if (_placed.Count == 0 || entity == null)
		{
			return false;
		}

		// While the server starts, nobody knows yet which ones it's about, and nothing else is there.
		return Data is { IsApplied: false } || Has(Invincible, entity) || (entity.net != null && HasSlot(entity.net.ID.Value));
	}

	private static bool HasSlot(ulong id)
	{
		foreach (var slot in _slots)
		{
			if (slot.Id == id)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>One of the places the map has for players, null when it leaves that to Rust.</summary>
	public static BasePlayer.SpawnPoint GetSpawnPoint()
	{
		if (_spawnPoints.Count == 0)
		{
			return null;
		}

		var (position, rotation) = _spawnPoints[Engine.Random.Range(0, _spawnPoints.Count)];
		return new BasePlayer.SpawnPoint { pos = position, rot = Quaternion.Euler(0f, rotation.eulerAngles.y, 0f) };
	}

	private static LootData FindLoot(string name)
	{
		if (string.IsNullOrEmpty(name) || Data?.Loot == null)
		{
			return null;
		}

		foreach (var loot in Data.Loot)
		{
			if (loot.Name == name)
			{
				return loot;
			}
		}

		return null;
	}

	private static void ApplyLoot(BaseEntity entity, EntityData options, bool isNew)
	{
		if (entity is not StorageContainer container || FindLoot(options.Loot) is not { } loot)
		{
			return;
		}

		if (container is LootContainer lootContainer)
		{
			_loot[entity.net.ID.Value] = loot;
			lootContainer.destroyOnEmpty = !loot.Stays;
			lootContainer.minSecondsBetweenRefresh = loot.RefreshMinutes * 54f;
			lootContainer.maxSecondsBetweenRefresh = loot.RefreshMinutes * 66f;

			if (isNew)
			{
				lootContainer.SpawnLoot();
			}

			return;
		}

		// Boxes, fridges and the like, which Rust itself never puts anything into.
		if (isNew)
		{
			Fill(container.inventory, loot);
		}

		if (loot.RefreshMinutes > 0f)
		{
			_refills.Add(new Refill { Id = entity.net.ID.Value, Loot = loot, DueAt = Engine.Time.realtimeSinceStartup + GetDelay(loot.RefreshMinutes) });
		}
	}

	/// <summary>Fills a loot container with what the map wants in it. False when that is up to Rust.</summary>
	public static bool FillLoot(LootContainer container)
	{
		if (_loot.Count == 0 || container.net == null || !_loot.TryGetValue(container.net.ID.Value, out var loot))
		{
			return false;
		}

		Fill(container.inventory, loot);
		container.HasBeenLooted = false;
		container.FirstLooterId = 0;
		return true;
	}

	/// <summary>Empties a container and puts in a few of the items, each of them at most once.</summary>
	public static void Fill(ItemContainer inventory, LootData loot)
	{
		inventory.Clear();
		ItemManager.DoRemoves();

		using var left = Pool.Get<PooledList<LootItemData>>();
		var weight = 0f;

		foreach (var item in loot.Items ?? [])
		{
			if (item.Weight > 0f && ItemManager.FindItemDefinition(item.Item) != null)
			{
				left.Add(item);
				weight += item.Weight;
			}
		}

		var count = Mathf.Min(left.Count, Engine.Random.Range(loot.Min, Mathf.Max(loot.Min, loot.Max) + 1));
		inventory.capacity = Mathf.Max(inventory.capacity, count);

		for (; count > 0; count--)
		{
			var pick = Engine.Random.Range(0f, weight);
			var index = 0;

			while (index < left.Count - 1 && (pick -= left[index].Weight) > 0f)
			{
				index++;
			}

			var picked = left[index];
			left.RemoveAt(index);
			weight -= picked.Weight;
			AddItem(inventory, picked, Engine.Random.Range(picked.Min, Mathf.Max(picked.Min, picked.Max) + 1));
		}
	}

	private static void AddItem(ItemContainer inventory, LootItemData data, int amount)
	{
		if (amount <= 0)
		{
			return;
		}

		Item item;

		if (data.IsBlueprint)
		{
			item = ItemManager.CreateByItemID(BlueprintId, amount);

			if (item != null)
			{
				item.blueprintTarget = data.Item;
			}
		}
		else
		{
			item = ItemManager.CreateByItemID(data.Item, amount);
			item?.OnVirginSpawn();
		}

		if (item != null && !item.MoveToContainer(inventory))
		{
			item.Remove();
		}
	}

	private static ShopData FindShop(string name)
	{
		foreach (var shop in Data?.Shops ?? [])
		{
			if (shop.Name == name)
			{
				return shop;
			}
		}

		return null;
	}

	private static void ApplyShop(BaseEntity entity, EntityData options)
	{
		if (entity is not NPCVendingMachine machine || string.IsNullOrEmpty(options.Shop) || FindShop(options.Shop) is not { } shop)
		{
			return;
		}

		if (!_orders.TryGetValue(shop.Name, out var orders))
		{
			_orders[shop.Name] = orders = ScriptableObject.CreateInstance<NPCVendingOrder>();
			orders.name = shop.Name;
			orders.orders = (shop.Orders ?? []).Select(GetOrder).Where(x => x != null).ToArray();
		}

		if (orders.orders.Length == 0)
		{
			return;
		}

		machine.alternativeVendingOrders = null;
		machine.vendingOrders = orders;
		machine.refillTimes = null;
		machine.BypassDynamicPricing = shop.FixedPrices;
		machine.shopName = shop.Name;
		machine.InstallFromVendingOrders();
		machine.UpdateMapMarker();
		machine.SendNetworkUpdate();
	}

	private static NPCVendingOrder.Entry GetOrder(OrderData data)
	{
		if (ItemManager.FindItemDefinition(data.Item) is not { } item || ItemManager.FindItemDefinition(data.Currency) is not { } currency)
		{
			return null;
		}

		return new NPCVendingOrder.Entry
		{
			sellItem = item,
			sellItemAmount = Mathf.Max(1, data.Amount),
			sellItemAsBP = data.IsBlueprint,
			currencyItem = currency,
			currencyAmount = Mathf.Max(1, data.Price),
			maxStock = Mathf.Max(1, data.Stock),
			refillAmount = Mathf.Max(1, data.Stock),
			refillDelay = Mathf.Max(1f, data.RefillMinutes * 60f),
			// Only matters with more orders than fit: then every start picks other ones.
			randomDetails = new NPCVendingOrder.EntryRandom { weight = 1f }
		};
	}

	private static string GetStatePath() => $"{World.SaveFolderName}/{Path.GetFileNameWithoutExtension(World.SaveFileName)}.carbon.map.json";

	/// <summary>Which map a state is about: the index of an entity means something else in another one.</summary>
	private static string GetStateKey() => $"{World.Checksum}.{World.Timestamp}";

	/// <summary>Remembers which entities are the map's own. Cars for example aren't where the map has them after a while.</summary>
	private static void SaveState()
	{
		if (_slots.Count == 0)
		{
			return;
		}

		var state = _state;
		state.Map = GetStateKey();
		state.Ids.Clear();
		state.Due.Clear();

		foreach (var slot in _slots)
		{
			if (slot.DueAt != 0f)
			{
				state.Due[slot.Placed.Index] = Mathf.Max(0f, slot.DueAt - Engine.Time.realtimeSinceStartup);
			}
			else
			{
				state.Ids[slot.Placed.Index] = slot.Id;
			}
		}

		try
		{
			OsEx.File.Create(GetStatePath(), JsonConvert.SerializeObject(state));
		}
		catch (Exception ex)
		{
			Logger.Error("Couldn't save which entities belong to the map", ex);
		}
	}

	private static void LoadState()
	{
		_state = new StateData();

		if (!World.LoadedFromSave || !OsEx.File.Exists(GetStatePath()))
		{
			return;
		}

		try
		{
			if (JsonConvert.DeserializeObject<StateData>(OsEx.File.ReadText(GetStatePath())) is { } state && state.Map == GetStateKey())
			{
				_state = state;
			}
		}
		catch (Exception ex)
		{
			Logger.Error("Couldn't read which entities belong to the map", ex);
		}
	}

	private class StateData
	{
		[JsonProperty("map")] public string Map { get; set; }
		[JsonProperty("ids")] public Dictionary<int, ulong> Ids { get; set; } = [];

		/// <summary>Seconds until the next one, of those that were gone.</summary>
		[JsonProperty("due")] public Dictionary<int, float> Due { get; set; } = [];
	}

	/// <summary>What holds for everything placed on the map. Minutes are how long it takes to come back, 0 is never.</summary>
	public class RulesData
	{
		[JsonProperty("lootMinutes")] public float LootMinutes { get; set; }
		[JsonProperty("resourceMinutes")] public float ResourceMinutes { get; set; }
		[JsonProperty("junkPileMinutes")] public float JunkPileMinutes { get; set; }
		[JsonProperty("npcMinutes")] public float NpcMinutes { get; set; }
		[JsonProperty("vehicleMinutes")] public float VehicleMinutes { get; set; }

		/// <summary>Nothing damages the rest of it, and it doesn't decay or get picked up.</summary>
		[JsonProperty("protect")] public bool Protect { get; set; }
	}

	public class LootData
	{
		[JsonProperty("name")] public string Name { get; set; }

		/// <summary>How many different items there are at least and at most.</summary>
		[JsonProperty("min")] public int Min { get; set; }
		[JsonProperty("max")] public int Max { get; set; }
		[JsonProperty("refreshMinutes")] public float RefreshMinutes { get; set; }

		/// <summary>Whether it's still there after someone took everything.</summary>
		[JsonProperty("stays")] public bool Stays { get; set; }
		[JsonProperty("items")] public LootItemData[] Items { get; set; }
	}

	public class LootItemData
	{
		[JsonProperty("item")] public int Item { get; set; }
		[JsonProperty("min")] public int Min { get; set; }
		[JsonProperty("max")] public int Max { get; set; }

		/// <summary>How likely it's picked, compared to the others.</summary>
		[JsonProperty("weight")] public float Weight { get; set; }
		[JsonProperty("blueprint")] public bool IsBlueprint { get; set; }
	}

	public class ShopData
	{
		[JsonProperty("name")] public string Name { get; set; }

		/// <summary>Whether prices stay the same, no matter how much is sold.</summary>
		[JsonProperty("fixedPrices")] public bool FixedPrices { get; set; }
		[JsonProperty("orders")] public OrderData[] Orders { get; set; }
	}

	public class OrderData
	{
		[JsonProperty("item")] public int Item { get; set; }
		[JsonProperty("amount")] public int Amount { get; set; }
		[JsonProperty("blueprint")] public bool IsBlueprint { get; set; }
		[JsonProperty("currency")] public int Currency { get; set; }
		[JsonProperty("price")] public int Price { get; set; }
		[JsonProperty("stock")] public int Stock { get; set; }
		[JsonProperty("refillMinutes")] public float RefillMinutes { get; set; }
	}
}
