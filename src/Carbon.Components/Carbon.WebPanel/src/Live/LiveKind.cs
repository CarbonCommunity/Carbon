using Rust.Ai.Gen2;

namespace Carbon;

/// <summary>What the panel makes of an entity. It gets these numbers, so only add at the end.</summary>
internal enum LiveKind : byte
{
	/// <summary>Has nothing to show, or the map has it already. Never sent.</summary>
	Hidden,
	Other,
	Player,
	Npc,
	Animal,
	Vehicle,
	Building,
	Deployed,
	Loot,
	Item,
	Corpse,
	Resource,
	/// <summary>Rockets, thrown and planted explosives, and fire.</summary>
	Danger
}

/// <summary>What all entities of a prefab have in common.</summary>
internal sealed class LiveLook
{
	private static readonly Dictionary<uint, LiveLook> known = [];

	public uint Id;
	public string Path;
	public LiveKind Kind;
	/// <summary>Where nobody has the game's files, a box of this size stands in for the model.</summary>
	public Bounds Bounds;

	/// <summary>Of the prefab the entity is from. A wall of stone looks like another one, see <see cref="OfPart"/>.</summary>
	public static LiveLook Of(BaseEntity entity)
	{
		if (!known.TryGetValue(entity.prefabID, out var look))
		{
			known[entity.prefabID] = look = new()
			{
				Id = entity.prefabID,
				Path = entity.PrefabName ?? string.Empty,
				Kind = FindKind(entity),
				Bounds = entity.bounds
			};
		}
		return look;
	}

	/// <summary>For a prefab that isn't an entity, such as a wall of stone or an effect.</summary>
	public static LiveLook OfPart(uint id, LiveKind kind = LiveKind.Other, Bounds bounds = default)
	{
		if (!known.TryGetValue(id, out var look))
		{
			known[id] = look = new() { Id = id, Path = StringPool.Get(id) ?? string.Empty, Kind = kind, Bounds = bounds };
		}
		return look;
	}

	private static LiveKind FindKind(BaseEntity entity)
	{
		return entity switch
		{
			// The map asks for what grows by itself, and players have what they hold in their hands.
			TreeEntity or BushEntity or MapMarker or PointEntity or HeldEntity => LiveKind.Hidden,
			NPCPlayer or ScientistNPC2 => LiveKind.Npc,
			BasePlayer => LiveKind.Player,
			BaseNpc or BaseNPC2 => LiveKind.Animal,
			LootContainer => LiveKind.Loot,
			BaseVehicle or PatrolHelicopter or CargoShip or CargoPlane or HotAirBalloon or BradleyAPC => LiveKind.Vehicle,
			BuildingBlock => LiveKind.Building,
			WorldItem => LiveKind.Item,
			BaseCorpse or DroppedItemContainer => LiveKind.Corpse,
			ResourceEntity or CollectibleEntity => LiveKind.Resource,
			TimedExplosive or FireBall => LiveKind.Danger,
			DecayEntity or BaseMountable or IOEntity or StorageContainer => LiveKind.Deployed,
			_ => LiveKind.Other
		};
	}
}
