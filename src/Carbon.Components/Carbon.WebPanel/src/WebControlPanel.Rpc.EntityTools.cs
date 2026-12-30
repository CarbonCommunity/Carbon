using Facepunch;

namespace Carbon;

/// <summary>What the tools of the live map do: put entities into the world, move them, copy them, take them away and change what they are.</summary>
public static partial class WebControlPanel
{
	/// <summary>No panel has more selected than this.</summary>
	private const int MostEntities = 500;

	/// <summary>All flags the game has. That there is an answer also tells the panel that this server has the tools.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntityTools(BridgeRead read)
	{
		var flags = (BaseEntity.Flags[])Enum.GetValues(typeof(BaseEntity.Flags));
		var write = StartRpcResponse();
		write.WriteObject(flags.Length);
		for (int i = 0; i < flags.Length; i++)
		{
			write.WriteObject(flags[i].ToString());
			write.WriteObject((int)flags[i]);
		}
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>The paths of all prefabs that can be spawned.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntityPrefabs(BridgeRead read)
	{
		var paths = GameManifest.Current.entities;
		AnswerWithMessage(read, PackAnswer(nameof(RPC_EntityPrefabs), writer =>
		{
			writer.Write(paths.Length);
			for (int i = 0; i < paths.Length; i++)
			{
				WriteText(writer, paths[i].ToLowerInvariant());
			}
		}));
	}

	/// <summary>Spawns a prefab. Answers with what is wrong, or nothing and the net ID.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntitySpawn(BridgeRead read)
	{
		var path = read.String();
		var place = ReadPlace(read);
		var entity = Spawn(path, place, out var problem);
		if (entity != null)
		{
			Logger.Log($"{NameOf(read.Connection)} spawned {entity.ShortPrefabName} [{entity.net.ID}] at {place.position} with the Control Panel");
		}
		RpcResponse(read, problem, entity == null ? 0UL : entity.net.ID.Value);
	}

	private static BaseEntity Spawn(string path, Place place, out string problem)
	{
		problem = string.Empty;
		if (!Array.Exists(GameManifest.Current.entities, x => x.Equals(path, StringComparison.OrdinalIgnoreCase)))
		{
			problem = "This server doesn't have that entity.";
			return null;
		}
		if (!EntityMover.CanBeAt(null, place.position))
		{
			problem = "That's too far outside of the map.";
			return null;
		}
		BaseEntity entity = null;
		try
		{
			entity = GameManager.server.CreateEntity(path.ToLowerInvariant(), place.position, place.rotation);
			if (entity == null)
			{
				problem = "The game doesn't let anyone spawn that.";
				return null;
			}
			EntityMover.SetScale(entity, place.scale);
			if (entity is DecayEntity decaying)
			{
				decaying.AttachToBuilding((DecayEntity)null);
			}
			if (entity is BasePlayer player)
			{
				player.OverrideViewAngles(new Vector3(0f, place.rotation.eulerAngles.y, 0f));
			}
			if (entity is BuildingBlock block)
			{
				block.blockDefinition = PrefabAttribute.server.Find<Construction>(block.prefabID);
				block.SetGrade(block.blockDefinition.defaultGrade.gradeBase.type);
			}
			entity.Spawn();
			if (entity.TryGetComponent<EntityParentSettings>(out var settings))
			{
				settings.TryDetachChildren(entity);
			}
			if (entity is BuildingBlock { currentGrade: not null } built)
			{
				built.SetHealthToMax();
			}
			if (entity.IsValid() && !entity.IsDestroyed)
			{
				entity.UpdateNetworkGroup();
				EntitySupport.Check([entity]);
				return entity;
			}
			problem = "The game removed it right away.";
		}
		catch (Exception ex)
		{
			Logger.Error($"Failed to spawn {path} for the Control Panel", ex);
			problem = "The game failed to spawn it. The server console says why.";
			if (entity != null && !entity.IsDestroyed)
			{
				entity.Kill();
			}
		}
		return null;
	}

	/// <summary>
	/// Moves entities. Several times a second while someone drags them, which has no answer, and then once where they let go. That answers with what
	/// is wrong, or nothing.
	/// </summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntitiesMove(BridgeRead read)
	{
		var isFinal = read.Bool();
		var problem = string.Empty;
		var count = Math.Min(read.Int32(), MostEntities);
		using var settled = Pool.Get<PooledList<BaseEntity>>();
		for (int i = 0; i < count; i++)
		{
			var entity = FindEntity(read.UInt64());
			var parts = (EntityMover.Parts)read.UInt8();
			var place = ReadPlace(read);
			if (entity == null)
			{
				problem = EntityGone;
				continue;
			}
			var own = EntityMover.Move(entity, parts, place.position, place.rotation, place.scale, isFinal);
			if (own.Length > 0)
			{
				problem = own;
			}
			else
			{
				settled.Add(entity);
			}
		}
		if (isFinal)
		{
			// All at once, as they may hold each other.
			EntitySupport.Check(settled);
			RpcResponse(read, problem);
		}
	}

	/// <summary>Makes another one of each, with all that is in and on it. Answers with the net IDs in the same order, 0 for those that can't be copied.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntitiesCopy(BridgeRead read)
	{
		var copies = new ulong[Math.Min(read.Int32(), MostEntities)];
		for (int i = 0; i < copies.Length; i++)
		{
			var entity = FindEntity(read.UInt64());
			var place = ReadPlace(read);
			if (entity == null || !EntityMover.CanBeAt(entity, place.position) || entity is BasePlayer { IsNpc: false })
			{
				continue;
			}
			var packed = EntityCopies.Pack(entity);
			var copy = packed == null ? null : EntityCopies.Paste(packed, place.position, place.rotation);
			// What isn't saved can still be another one of the same kind.
			copy ??= Spawn(entity.PrefabName, place, out _);
			if (copy == null)
			{
				continue;
			}
			if (EntityMover.SetScale(copy, place.scale))
			{
				EntityMover.Rebuild(copy);
			}
			copies[i] = copy.net.ID.Value;
		}
		var write = StartRpcResponse();
		write.WriteObject(copies.Length);
		for (int i = 0; i < copies.Length; i++)
		{
			write.WriteObject(copies[i]);
		}
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Takes entities away. Answers with a number for each that brings it back, 0 for those that can't, and -1 for what is still there.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntitiesRemove(BridgeRead read)
	{
		var numbers = new int[Math.Min(read.Int32(), MostEntities)];
		for (int i = 0; i < numbers.Length; i++)
		{
			var entity = FindEntity(read.UInt64());
			if (entity == null)
			{
				continue;
			}
			// They would lose all they have. That takes more than a key on the keyboard.
			if (entity is BasePlayer { IsNpc: false } player && player.userID.IsSteamId())
			{
				numbers[i] = -1;
				continue;
			}
			numbers[i] = EntityCopies.Keep(entity);
			Logger.Log($"{NameOf(read.Connection)} removed {entity.ShortPrefabName} [{entity.net.ID}] at {entity.transform.position} with the Control Panel");
			entity.Kill();
		}
		var write = StartRpcResponse();
		write.WriteObject(numbers.Length);
		for (int i = 0; i < numbers.Length; i++)
		{
			write.WriteObject(numbers[i]);
		}
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Brings back what was removed, by those numbers. Answers with the net IDs in the same order, which are new, or 0.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.EntitiesEdit)]
	private static void RPC_EntitiesRestore(BridgeRead read)
	{
		var restored = new ulong[Math.Min(read.Int32(), MostEntities)];
		for (int i = 0; i < restored.Length; i++)
		{
			restored[i] = EntityCopies.BringBack(read.Int32()) is { } entity ? entity.net.ID.Value : 0;
		}
		var write = StartRpcResponse();
		write.WriteObject(restored.Length);
		for (int i = 0; i < restored.Length; i++)
		{
			write.WriteObject(restored[i]);
		}
		SendRpcResponse(read.Connection, write);
	}

	private struct Place
	{
		public Vector3 position;
		public Quaternion rotation;
		public float scale;
	}

	private static Place ReadPlace(BridgeRead read)
	{
		var position = new Vector3(read.Float(), read.Float(), read.Float());
		var rotation = new Quaternion(read.Float(), read.Float(), read.Float(), read.Float());
		var scale = read.Float();
		var length = (rotation.x * rotation.x) + (rotation.y * rotation.y) + (rotation.z * rotation.z) + (rotation.w * rotation.w);
		// One that isn't a rotation breaks the physics.
		return new Place { position = position, rotation = IsFinite(length) && length > 0.5f ? rotation.normalized : Quaternion.identity, scale = scale };
	}

	private static BaseEntity FindEntity(ulong id)
	{
		var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity;
		return entity.IsValid() && !entity.IsDestroyed ? entity : null;
	}

	private static string NameOf(BridgeConnection connection)
	{
		return (connection.Reference as Account)?.Name ?? "Someone";
	}
}
