using Facepunch;
using Facepunch.Math;
using Newtonsoft.Json;

namespace Carbon;

/// <summary>
/// Entities that stay where they are although nothing holds them. The game breaks those as soon as something next to them changes, which would take
/// what somebody put in the air with the panel. Once something holds them again they are like any other, so nothing hangs around after a raid only
/// because it was dragged once.
/// </summary>
internal static class EntitySupport
{
	private sealed class State
	{
		/// <summary>When the save began that the net IDs are from. They start over with another one.</summary>
		public int save;
		public Dictionary<ulong, bool> kept;
	}

	/// <summary>By net ID, with whether they also stay when something holds them, because someone wanted it that way.</summary>
	private static Dictionary<ulong, bool> kept = [];

	private static string StatePath => $"{World.SaveFolderName}/{Path.GetFileNameWithoutExtension(World.SaveFileName)}.carbon.support.json";
	private static int SaveTime => Epoch.FromDateTime(SaveRestore.SaveCreatedTime);

	/// <summary>Whether the game leaves it alone. Also what someone has in their hand right now.</summary>
	public static bool IsKeptUp(BaseEntity entity)
	{
		return entity.IsValid() && (kept.ContainsKey(entity.net.ID.Value) || EntityMover.IsHeld(entity));
	}

	/// <summary>Whether it needs something that holds it. The others fall by themselves or stay anywhere, like a foundation.</summary>
	public static bool NeedsSupport(BaseEntity entity)
	{
		return entity is Elevator { IsStatic: false } || IsBlock(entity, out _) || entity.TryGetComponent<GroundWatch>(out _);
	}

	/// <summary>What the switch in the panel shows.</summary>
	public static bool IsUp(BaseEntity entity)
	{
		return kept.ContainsKey(entity.net.ID.Value) || (IsBlock(entity, out var block) && block.grounded);
	}

	/// <summary>
	/// What the switch in the panel does. Off, nothing happens to it right away: it breaks with the next change around it, the way it would without
	/// the panel.
	/// </summary>
	public static void Set(BaseEntity entity, bool isUp)
	{
		var id = entity.net.ID.Value;
		if (isUp)
		{
			kept[id] = !Hangs(entity);
		}
		else
		{
			kept.Remove(id);
		}
		Apply(entity, isUp);
		entity.SendNetworkUpdate();
		Write();
	}

	/// <summary>For what was just put somewhere: keeps up what hangs in the air, and nothing else. The same for the blocks that were or are on it.</summary>
	public static void Check(List<BaseEntity> entities)
	{
		// What they stand on may have moved in this frame as well.
		Physics.SyncTransforms();
		var moved = entities.Where(x => x.IsValid() && !x.IsDestroyed).ToHashSet();
		var all = moved.ToHashSet();
		foreach (var entity in moved)
		{
			AddThoseOn(all, entity);
		}
		Relink(moved);
		foreach (var entity in moved)
		{
			AddThoseOn(all, entity);
		}
		var isNew = false;
		// What is below holds what is above.
		foreach (var entity in all.OrderBy(x => x.transform.position.y))
		{
			isNew |= Check(entity);
		}
		if (isNew)
		{
			Write();
		}
	}

	/// <summary>Answers whether that is new.</summary>
	private static bool Check(BaseEntity entity)
	{
		if (!NeedsSupport(entity))
		{
			return false;
		}
		var id = entity.net.ID.Value;
		var wasKept = kept.TryGetValue(id, out var isWanted);
		// The latter is kept up by something else, like the map it came with.
		if (isWanted || (!wasKept && IsUp(entity)))
		{
			return false;
		}
		var hangs = Hangs(entity);
		Apply(entity, hangs);
		if (hangs == wasKept)
		{
			return false;
		}
		if (hangs)
		{
			kept[id] = false;
		}
		else
		{
			kept.Remove(id);
		}
		entity.SendNetworkUpdate();
		return true;
	}

	/// <summary>By the rules the game breaks it by.</summary>
	private static bool Hangs(BaseEntity entity)
	{
		if (entity is Elevator { IsStatic: false } elevator && elevator.GetElevatorInDirection(Elevator.Direction.Down) == null && !elevator.HasFloorSocketConnection())
		{
			return true;
		}
		if (IsBlock(entity, out var block))
		{
			Apply(block, false);
			if (block.cachedStability < ConVar.Stability.collapse)
			{
				return true;
			}
		}
		return entity.TryGetComponent<GroundWatch>(out var watch) && (!watch.OnGround() || (watch.needBuildingBlock && !watch.HasBuildingBlock()));
	}

	/// <summary>Only blocks know it by themselves. The game asks for the others, see WebPanelCore.</summary>
	private static void Apply(BaseEntity entity, bool isUp)
	{
		if (!IsBlock(entity, out var block))
		{
			return;
		}
		block.grounded = isUp;
		// It has none of them while it's kept up. They are made once, and it would break without them later.
		block.InitializeSupports();
		block.cachedStability = block.SupportValue(out _);
		block.cachedDistanceFromGround = block.DistanceFromGround();
	}

	/// <summary>Walls, floors and the like. Foundations stay anywhere, that is how they are made.</summary>
	private static bool IsBlock(BaseEntity entity, out StabilityEntity block)
	{
		block = entity as StabilityEntity;
		if (block == null)
		{
			return false;
		}
		var prefab = GameManager.server.FindPrefab(entity.prefabID);
		return prefab == null || !prefab.TryGetComponent<StabilityEntity>(out var made) || !made.grounded;
	}

	/// <summary>
	/// The game finds out once what a block is connected to, and that stays the same wherever it goes. Those that moved together are still connected to
	/// each other. That is most of a base, and comparing all of their sockets would stop the server for a moment.
	/// </summary>
	private static void Relink(HashSet<BaseEntity> moved)
	{
		var anew = new HashSet<BaseEntity>();
		// All of them first: most sockets only take one, so an old connection would be in the way of a new one.
		foreach (var entity in moved)
		{
			if (!entity.linkedToNeighbours || !LetGoOfOthers(entity, moved))
			{
				entity.links.ClearLinks();
				anew.Add(entity);
			}
		}
		foreach (var entity in moved)
		{
			if (anew.Contains(entity))
			{
				entity.RefreshEntityLinks();
			}
			else
			{
				LinkToOthers(entity, moved);
			}
		}
	}

	private static void LinkToOthers(BaseEntity entity, HashSet<BaseEntity> moved)
	{
		using var around = Pool.Get<PooledList<BaseEntity>>();
		var bounds = entity.WorldSpaceBounds();
		Vis.Entities(bounds.position, bounds.extents.magnitude + 1f, around);
		for (int i = 0; i < around.Count; i++)
		{
			if (around[i].isServer && !moved.Contains(around[i]))
			{
				entity.LinkToEntity(around[i]);
			}
		}
		entity.RefreshFaces();
	}

	/// <summary>Answers whether it still fits to those that moved with it. Each of them can also go its own way, like down to the ground.</summary>
	private static bool LetGoOfOthers(BaseEntity entity, HashSet<BaseEntity> moved)
	{
		var (position, rotation) = (entity.transform.position, entity.transform.rotation);
		for (int i = 0; i < entity.links.Count; i++)
		{
			var link = entity.links[i];
			for (int c = link.connectionCount - 1; c >= 0; c--)
			{
				var other = link.connectionArray[c];
				if (!moved.Contains(other.owner))
				{
					other.Remove(link);
					link.Remove(other);
				}
				else if (!link.socket.CanConnect(position, rotation, other.socket, other.owner.transform.position, other.owner.transform.rotation))
				{
					return false;
				}
			}
		}
		return true;
	}

	private static void AddThoseOn(HashSet<BaseEntity> all, BaseEntity entity)
	{
		for (int i = 0; i < entity.links.Count; i++)
		{
			var link = entity.links[i];
			if (!link.IsFemale())
			{
				continue;
			}
			for (int c = 0; c < link.connections.Length; c++)
			{
				if (link.connections[c].owner is { IsDestroyed: false } owner && owner.IsValid())
				{
					all.Add(owner);
				}
			}
		}
	}

	/// <summary>Once everything of the save is there.</summary>
	public static void Load()
	{
		kept.Clear();
		if (!World.LoadedFromSave || !File.Exists(StatePath))
		{
			return;
		}
		try
		{
			if (JsonConvert.DeserializeObject<State>(File.ReadAllText(StatePath)) is not { kept: not null } state || state.save != SaveTime)
			{
				return;
			}
			kept = state.kept;
		}
		catch (Exception ex)
		{
			Logger.Error("Couldn't read which entities stay in the air", ex);
			return;
		}
		foreach (var (id, isWanted) in kept.ToArray())
		{
			if (BaseNetworkable.serverEntities.Find(new NetworkableId(id)) is not BaseEntity entity)
			{
				continue;
			}
			if (isWanted)
			{
				Apply(entity, true);
			}
			else
			{
				// After a crash it can be where it was before that.
				Check(entity);
			}
		}
	}

	private static void Write()
	{
		var gone = kept.Keys.Where(x => BaseNetworkable.serverEntities.Find(new NetworkableId(x)) == null).ToArray();
		for (int i = 0; i < gone.Length; i++)
		{
			kept.Remove(gone[i]);
		}
		try
		{
			File.WriteAllText(StatePath, JsonConvert.SerializeObject(new State { save = SaveTime, kept = kept }));
		}
		catch (Exception ex)
		{
			Logger.Error("Couldn't save which entities stay in the air", ex);
		}
	}
}
