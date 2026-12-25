using Facepunch;
using Newtonsoft.Json;
using Rust.Ai.Gen2;

namespace Carbon.Components;

/// <summary>NPCs of the map with settings of their own: health, outfit, weapon, ranges, loot and the route they walk.</summary>
public static partial class WorldExtras
{
	private static readonly Dictionary<ulong, LootData> _npcLoot = [];
	private static readonly Dictionary<(NpcData, PlayerInventoryProperties), PlayerInventoryProperties[]> _loadouts = [];
	private static readonly List<Walk> _walks = [];
	private static Walker _walker;

	private static NpcData FindNpc(string name)
	{
		if (string.IsNullOrEmpty(name) || Data?.Npcs == null)
		{
			return null;
		}

		foreach (var npc in Data.Npcs)
		{
			if (npc.Name == name)
			{
				return npc;
			}
		}

		return null;
	}

	private static RouteData FindRoute(string name)
	{
		if (string.IsNullOrEmpty(name) || Data?.Routes == null)
		{
			return null;
		}

		foreach (var route in Data.Routes)
		{
			if (route.Name == name && route.Nodes is { Length: > 1 })
			{
				return route;
			}
		}

		return null;
	}

	/// <summary>Whether an NPC is anything else than the game has it.</summary>
	private static bool IsOwnNpc(Placed placed)
	{
		return placed.Kind == PlacedKind.Npc && (FindNpc(placed.Options?.Npc) != null || FindRoute(placed.Options?.Route) != null);
	}

	/// <summary>Gives an NPC its settings and route. Works only between creating and spawning it.</summary>
	public static void PrepareNpc(BaseEntity entity, NpcData npc, RouteData route)
	{
		if (npc?.Health is > 0f && entity is BaseCombatEntity combatEntity)
		{
			combatEntity.startHealth = npc.Health.Value;
		}

		switch (entity)
		{
			case BaseNPC2:
				PrepareScientist(entity, npc, route);
				break;

			case NPCPlayer npcPlayer:
				PrepareNpcPlayer(npcPlayer, npc, route);
				break;
		}
	}

	/// <summary>The newer NPCs, which have a weapon but no inventory.</summary>
	private static void PrepareScientist(BaseEntity entity, NpcData npc, RouteData route)
	{
		if (npc != null && entity.TryGetComponent<SenseComponent>(out var senses))
		{
			if (npc.Sees is > 0f)
			{
				senses.LongRangeVisionRectangle.z = npc.Sees.Value;
				senses.ShortRangeVisionCone.range = Mathf.Min(senses.ShortRangeVisionCone.range, npc.Sees.Value);
				senses.touchDistance = Mathf.Min(senses.touchDistance, npc.Sees.Value);
			}

			if (npc.Hears is >= 0f)
			{
				senses.hearingRange = npc.Hears.Value;
			}
		}

		if (npc != null && entity.TryGetComponent<NpcShootingComponent>(out var shooting))
		{
			if (FindWeapon(npc, entity, x => x is BaseProjectile or FlameThrower) is { } weapon)
			{
				shooting.weaponItemDefinition = weapon;
			}

			shooting.damageModifier *= npc.Damage;

			if (npc.Spread > 0f)
			{
				shooting.closeRangeHitChance = Mathf.Clamp01(shooting.closeRangeHitChance / npc.Spread);
				shooting.midRangeHitChance = Mathf.Clamp01(shooting.midRangeHitChance / npc.Spread);
				shooting.longRangeHitChance = Mathf.Clamp01(shooting.longRangeHitChance / npc.Spread);
			}
		}

		if (!entity.TryGetComponent<FSMComponent>(out var fsm))
		{
			return;
		}

		if (FindLoot(npc?.Loot) != null)
		{
			fsm.dead.LootSpawnSlots = [];
		}

		switch (fsm)
		{
			case Scientist2FSM scientist:
				scientist.patrol = GetPatrol(scientist.patrol, npc, route);
				break;

			case Scientist2FSM_Heavy heavy:
				heavy.patrol = GetPatrol(heavy.patrol, npc, route);
				break;

			case Scientist2FSM_Shotgun shotgun:
				shotgun.patrol = GetPatrol(shotgun.patrol, npc, route);
				break;
		}
	}

	private static State_Patrol GetPatrol(State_Patrol patrol, NpcData npc, RouteData route)
	{
		if (route != null || npc?.Roams is 0f)
		{
			return new MapPatrol
			{
				speed = patrol.speed,
				Nodes = route?.Points ?? [],
				IsLoop = route is { Loop: true }
			};
		}

		if (npc?.Roams is > 0f)
		{
			var farthest = Mathf.Clamp(npc.Roams.Value, 1f, patrol.distanceRange.y);
			patrol.homeRadius = npc.Roams.Value;
			patrol.distanceRange = new Vector2(Mathf.Min(patrol.distanceRange.x, farthest), farthest);
		}

		return patrol;
	}

	/// <summary>The older NPCs, which are players with an inventory.</summary>
	private static void PrepareNpcPlayer(NPCPlayer entity, NpcData npc, RouteData route)
	{
		if (npc == null)
		{
			return;
		}

		entity.damageScale *= npc.Damage;

		if (entity is HumanNPC human && npc.Spread > 0f)
		{
			human.aimConeScale *= npc.Spread;
		}

		var weapon = FindWeapon(npc, entity, x => x is AttackEntity);

		if (weapon != null || HasOutfit(npc))
		{
			var own = entity.loadouts is { Length: > 0 } ? entity.loadouts[Engine.Random.Range(0, entity.loadouts.Length)] : null;

			if (!_loadouts.TryGetValue((npc, own), out var loadouts))
			{
				var loadout = ScriptableObject.CreateInstance<PlayerInventoryProperties>();
				loadout.niceName = npc.Name;
				loadout.giveBase = own;
				loadout.DeathIconPrefab = new GameObjectRef();
				loadout.belt = weapon != null ? [GetItem(weapon, npc.WeaponSkin)] : [];
				loadout.main = [];
				loadout.wear = [];

				foreach (var item in npc.Outfit ?? [])
				{
					if (ItemManager.FindItemDefinition(item.Item) is { } definition)
					{
						loadout.wear.Add(GetItem(definition, item.Skin));
					}
				}

				_loadouts[(npc, own)] = loadouts = [loadout];
			}

			entity.loadouts = loadouts;
		}

		if (!entity.TryGetComponent<BaseAIBrain>(out var brain))
		{
			return;
		}

		if (npc.Sees is > 0f)
		{
			brain.SenseRange = npc.Sees.Value;
		}

		if (npc.Hears is >= 0f)
		{
			brain.ListenRange = npc.Hears.Value;
		}

		if (npc.Loses is > 0f)
		{
			brain.TargetLostRange = npc.Loses.Value;
		}
	}

	private static bool HasOutfit(NpcData npc)
	{
		foreach (var item in npc.Outfit ?? [])
		{
			if (ItemManager.FindItemDefinition(item.Item) != null)
			{
				return true;
			}
		}

		return false;
	}

	private static PlayerInventoryProperties.ItemAmountSkinned GetItem(ItemDefinition definition, string skin)
	{
		return new PlayerInventoryProperties.ItemAmountSkinned { itemDef = definition, amount = 1f, skinOverride = ulong.TryParse(skin, out var id) ? id : 0 };
	}

	private static ItemDefinition FindWeapon(NpcData npc, BaseEntity entity, Func<HeldEntity, bool> isUsable)
	{
		if (npc.Weapon == 0)
		{
			return null;
		}

		if (ItemManager.FindItemDefinition(npc.Weapon) is { } definition && definition.TryGetComponent<ItemModEntity>(out var mod) &&
			mod.entityPrefab.Get() is { } prefab && prefab.TryGetComponent<HeldEntity>(out var held) && isUsable(held))
		{
			return definition;
		}

		Logger.Warn($"{entity.ShortPrefabName} can't use the weapon of '{npc.Name}' ({npc.Weapon}), so it keeps its own");
		return null;
	}

	/// <summary>Looks after an NPC that was just spawned: what it leaves behind, when it gives up and where it walks.</summary>
	private static void FollowNpc(Placed placed, BaseEntity entity)
	{
		var npc = FindNpc(placed.Options?.Npc);
		var route = FindRoute(placed.Options?.Route);

		if (FindLoot(npc?.Loot) is { } loot)
		{
			_npcLoot[entity.net.ID.Value] = loot;
		}

		var isWalker = entity is NPCPlayer && (route != null || npc?.Roams != null);
		var givesUp = entity is BaseNPC2 && npc?.Loses is > 0f;

		if (!isWalker && !givesUp)
		{
			return;
		}

		var walk = Pool.Get<Walk>();
		walk.Entity = entity;
		walk.Id = entity.net.ID.Value;
		walk.Home = entity.transform.position;
		walk.Forward = placed.Rotation * Vector3.forward;
		walk.Nodes = route?.Points ?? [];
		walk.IsLoop = route is { Loop: true };
		walk.Roams = npc?.Roams ?? 0f;
		walk.Loses = npc?.Loses ?? 0f;
		_walks.Add(walk);

		if (_walker == null)
		{
			_walker = Community.Runtime.RuntimeObject.AddComponent<Walker>();
			_walker.InvokeRepeating(_walker.Check, 0.5f, 0.5f);
		}
	}

	/// <summary>Puts the loot the map has for an NPC into its corpse. False when that is up to Rust.</summary>
	public static bool FillCorpse(BaseEntity npc, LootableCorpse corpse)
	{
		if (_npcLoot.Count == 0 || npc == null || npc.net == null || corpse.containers is not { Length: > 0 } || !_npcLoot.Remove(npc.net.ID.Value, out var loot))
		{
			return false;
		}

		Fill(corpse.containers[0], loot);
		return true;
	}

	/// <summary>Finds the next point of a route. Without a loop it goes back and forth.</summary>
	private static int GetNextNode(int node, int count, bool isLoop, ref int step)
	{
		if (isLoop)
		{
			return (node + 1) % count;
		}

		if (node + step < 0 || node + step >= count)
		{
			step = -step;
		}

		return node + step;
	}

	private static int GetNearestNode(Vector3[] nodes, Vector3 position)
	{
		var nearest = 0;

		for (var i = 1; i < nodes.Length; i++)
		{
			if (Vector3.Distance(nodes[i], position) < Vector3.Distance(nodes[nearest], position))
			{
				nearest = i;
			}
		}

		return nearest;
	}

	/// <summary>Walks one of the newer NPCs along a route, or keeps it in its place when there is none.</summary>
	public class MapPatrol : State_Patrol
	{
		private const float Reach = 4f;

		public Vector3[] Nodes = [];
		public bool IsLoop;

		private Vector3? _home;
		private Vector3 _forward;
		private int _node = -1;
		private int _step = 1;
		private bool _hasArrived;

		public override EFSMStateStatus OnStateEnter(FSMPayload payload)
		{
			Reset();

			if (_home == null)
			{
				_home = Owner.transform.position;
				_forward = Owner.transform.forward;
			}

			if (Nodes.Length != 0 && !_hasArrived)
			{
				_node = GetNearestNode(Nodes, Owner.transform.position);
			}

			_hasArrived = false;
			Go();

			ClientAnim.IsRelaxed = true;
			ClientAnim.IsAiming = false;
			Shooting.AllowShooting = false;
			return EFSMStateStatus.None;
		}

		public override EFSMStateStatus OnStateUpdate(float deltaTime)
		{
			if (Nodes.Length == 0)
			{
				if (!Agent.hasPath)
				{
					Agent.overrideDirectionWS = _forward;
				}

				return EFSMStateStatus.None;
			}

			if (Agent.hasPath && Agent.remainingDistance > 1f)
			{
				return EFSMStateStatus.None;
			}

			var isEnd = !IsLoop && (_node + _step < 0 || _node + _step >= Nodes.Length);
			_node = GetNextNode(_node, Nodes.Length, IsLoop, ref _step);

			if (!isEnd && Go())
			{
				return EFSMStateStatus.None;
			}

			_hasArrived = true;
			return EFSMStateStatus.Success;
		}

		private bool Go()
		{
			var target = Nodes.Length == 0 ? _home.Value : Nodes[_node];

			if (Nodes.Length == 0 && Vector3.Distance(target, Owner.transform.position) < 1.5f)
			{
				return true;
			}

			return Agent.SamplePosition(target, out var hit, Reach) && Agent.SetDestinationWithParams(hit.position, gait: speed);
		}
	}

	/// <summary>Where an NPC walks, and how far it goes after somebody.</summary>
	private class Walk : Pool.IPooled
	{
		public BaseEntity Entity;
		public ulong Id;
		public Vector3 Home;
		public Vector3 Forward;
		public Vector3[] Nodes;
		public bool IsLoop;
		public float Roams;
		public float Loses;
		public int Node = -1;
		public int Step = 1;
		public float NextAt;
		public bool IsReady;
		public bool IsFacing;

		public void EnterPool()
		{
			Entity = null;
			Id = 0;
			Nodes = null;
			Node = -1;
			Step = 1;
			NextAt = 0f;
			IsReady = false;
			IsFacing = false;
		}

		public void LeavePool()
		{
		}
	}

	/// <summary>Leaves the walking to the map while an older NPC has nothing better to do.</summary>
	private class MapRoamState : BaseAIBrain.BasicAIState
	{
		public MapRoamState() : base(AIState.Roam)
		{
		}
	}

	public class Walker : FacepunchBehaviour
	{
		public void Check()
		{
			for (var i = _walks.Count - 1; i >= 0; i--)
			{
				var walk = _walks[i];

				if (walk.Entity == null || walk.Entity.IsDestroyed || walk.Entity.net == null || walk.Entity.net.ID.Value != walk.Id)
				{
					_walks.RemoveAt(i);
					Pool.Free(ref walk);
					continue;
				}

				try
				{
					Check(walk);
				}
				catch (Exception ex)
				{
					Logger.Error($"Couldn't walk {walk.Entity.ShortPrefabName} at {walk.Home}", ex);
					_walks.RemoveAt(i);
					Pool.Free(ref walk);
				}
			}
		}

		private static void Check(Walk walk)
		{
			if (walk.Entity is not NPCPlayer npc)
			{
				if (walk.Entity.TryGetComponent<SenseComponent>(out var senses) && senses.Target is { } target && target.Distance(walk.Entity) > walk.Loses)
				{
					senses.ClearTarget();
				}

				return;
			}

			if (!npc.TryGetComponent<BaseAIBrain>(out var brain) || brain.states == null || brain.Navigator is not { } navigator || npc.IsDead())
			{
				return;
			}

			if (!walk.IsReady)
			{
				walk.IsReady = true;

				if (brain.states.ContainsKey(AIState.Roam))
				{
					brain.states[AIState.Roam] = new MapRoamState { brain = brain };
				}
			}

			if (brain.CurrentState is { StateType: not (AIState.None or AIState.Idle or AIState.Roam or AIState.Cooldown or AIState.NavigateHome or AIState.FollowPath) })
			{
				if (walk.IsFacing)
				{
					navigator.ClearFacingDirectionOverride();
				}

				walk.IsFacing = false;
				walk.Node = -1;
				return;
			}

			var position = npc.transform.position;
			var isThere = !navigator.Moving || Vector3Ex.Distance2D(navigator.Destination, position) < 1.5f;

			if (!isThere)
			{
				return;
			}

			if (walk.Nodes.Length != 0)
			{
				WalkRoute(walk, navigator, position);
			}
			else if (walk.Roams <= 0f)
			{
				StandGuard(walk, navigator, position);
			}
			else if (Engine.Time.time >= walk.NextAt)
			{
				var side = Engine.Random.insideUnitCircle * walk.Roams;
				walk.NextAt = Engine.Time.time + Engine.Random.Range(4f, 12f);
				Go(navigator, walk.Home + new Vector3(side.x, 0f, side.y));
			}
		}

		private static void WalkRoute(Walk walk, BaseNavigator navigator, Vector3 position)
		{
			if (Engine.Time.time < walk.NextAt)
			{
				return;
			}

			if (walk.Node == -1)
			{
				walk.Node = GetNearestNode(walk.Nodes, position);
			}
			else if (Vector3Ex.Distance2D(walk.Nodes[walk.Node], position) < 3f || !navigator.Moving)
			{
				var isEnd = !walk.IsLoop && (walk.Node + walk.Step < 0 || walk.Node + walk.Step >= walk.Nodes.Length);
				walk.Node = GetNextNode(walk.Node, walk.Nodes.Length, walk.IsLoop, ref walk.Step);

				if (isEnd)
				{
					walk.NextAt = Engine.Time.time + Engine.Random.Range(2f, 8f);
					return;
				}
			}

			Go(navigator, walk.Nodes[walk.Node]);
		}

		private static void StandGuard(Walk walk, BaseNavigator navigator, Vector3 position)
		{
			if (Vector3Ex.Distance2D(walk.Home, position) > 1.5f)
			{
				Go(navigator, walk.Home);
			}
			else if (!walk.IsFacing)
			{
				walk.IsFacing = true;
				navigator.SetFacingDirectionOverride(walk.Forward);
			}
		}

		private static void Go(BaseNavigator navigator, Vector3 target)
		{
			if (RustNavMeshHelpers.SamplePosition(target, out var hit, 4f, RustNavMeshHelpers.AllAreas))
			{
				navigator.SetDestination(hit.position, BaseNavigator.NavigationSpeed.Slow);
			}
		}
	}

	/// <summary>How some of the map's NPCs are. What is null stays as the game has it.</summary>
	public class NpcData
	{
		[JsonProperty("name")] public string Name { get; set; }
		[JsonProperty("health")] public float? Health { get; set; }

		/// <summary>Only for NPCs with an inventory. The newer scientists have none.</summary>
		[JsonProperty("outfit")] public NpcItemData[] Outfit { get; set; }

		/// <summary>The ID of an item, 0 for the weapon it has anyway.</summary>
		[JsonProperty("weapon")] public int Weapon { get; set; }
		[JsonProperty("weaponSkin")] public string WeaponSkin { get; set; }

		/// <summary>How many times the damage it does.</summary>
		[JsonProperty("damage")] public float Damage { get; set; } = 1f;

		/// <summary>How many times as far its shots go astray.</summary>
		[JsonProperty("spread")] public float Spread { get; set; } = 1f;

		/// <summary>The meters it sees, hears and goes after somebody.</summary>
		[JsonProperty("sees")] public float? Sees { get; set; }
		[JsonProperty("hears")] public float? Hears { get; set; }
		[JsonProperty("loses")] public float? Loses { get; set; }

		/// <summary>The meters it walks away from its place, 0 to stand still. A route goes first.</summary>
		[JsonProperty("roams")] public float? Roams { get; set; }

		/// <summary>The name of the loot in its corpse.</summary>
		[JsonProperty("loot")] public string Loot { get; set; }
	}

	public class NpcItemData
	{
		[JsonProperty("item")] public int Item { get; set; }
		[JsonProperty("skin")] public string Skin { get; set; }
	}

	/// <summary>A way for NPCs to walk. Without a loop they go back and forth.</summary>
	public class RouteData
	{
		[JsonProperty("name")] public string Name { get; set; }
		[JsonProperty("loop")] public bool Loop { get; set; }
		[JsonProperty("nodes")] public float[][] Nodes { get; set; }

		/// <summary>The same as vectors, for everything that walks it.</summary>
		[JsonIgnore] internal Vector3[] Points => _points ??= Nodes.ToVectors();

		private Vector3[] _points;
	}
}
