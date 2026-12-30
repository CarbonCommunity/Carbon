namespace Carbon;

/// <summary>
/// Puts entities somewhere else while someone drags them on the live map. Players see them follow, and what falls or drives by itself is held
/// until it is let go.
/// </summary>
internal static class EntityMover
{
	/// <summary>Someone who drags something tells where it is several times a second. After this long without a word the panel is gone.</summary>
	private const float LetGoAfter = 5f;
	private const float SmallestScale = 0.01f;
	private const float LargestScale = 100f;

	/// <summary>What is new about where something is. The rest stays the way it is by now, like where a player looks while they are dragged.</summary>
	[Flags]
	public enum Parts : byte
	{
		Position = 1,
		Rotation = 2,
		Scale = 4
	}

	private struct Held
	{
		public BaseEntity entity;
		public Rigidbody body;
		public bool wasKinematic;
		public float until;
	}

	private static readonly List<Held> held = [];

	/// <summary>Lets go of what nobody drags anymore.</summary>
	public static void Frame()
	{
		for (int i = held.Count - 1; i >= 0; i--)
		{
			if (held[i].until < Time.realtimeSinceStartup || !held[i].entity.IsValid())
			{
				LetGo(i);
			}
		}
	}

	public static void Shutdown()
	{
		while (held.Count > 0)
		{
			LetGo(held.Count - 1);
		}
	}

	/// <summary>Answers with what is wrong, or nothing.</summary>
	public static string Move(BaseEntity entity, Parts parts, Vector3 position, Quaternion rotation, float scale, bool isFinal)
	{
		if (!parts.HasFlag(Parts.Position))
		{
			position = entity.transform.position;
		}
		else if (!CanBeAt(entity, position))
		{
			return "That's too far outside of the map.";
		}
		if (entity is BasePlayer player)
		{
			MovePlayer(player, parts, position, rotation, isFinal);
			return string.Empty;
		}
		Hold(entity);
		var isResized = parts.HasFlag(Parts.Scale) && SetScale(entity, scale);
		if (parts.HasFlag(Parts.Position) && entity.TryGetComponent<BaseNavigator>(out var navigator) && navigator.Agent != null)
		{
			navigator.Warp(position);
		}
		entity.transform.SetPositionAndRotation(position, parts.HasFlag(Parts.Rotation) ? rotation : entity.transform.rotation);
		Tell(entity);
		if (isFinal)
		{
			LetGo(held.FindIndex(x => x.entity == entity));
			Settle(entity, isResized);
		}
		return string.Empty;
	}

	/// <summary>The game destroys what gets further away than this.</summary>
	public static bool CanBeAt(BaseEntity entity, Vector3 position)
	{
		return !position.IsNaNOrInfinity() && ValidBounds.Test(entity, position);
	}

	/// <summary>Players only see another size when they are told to look for it. Answers whether it changed.</summary>
	public static bool SetScale(BaseEntity entity, float scale)
	{
		scale = Mathf.Clamp(scale, SmallestScale, LargestScale);
		var transform = entity.transform;
		if (float.IsNaN(scale) || Mathf.Abs(transform.localScale.x - scale) < 0.0001f)
		{
			return false;
		}
		transform.localScale = Vector3.one * scale;
		// The live map and the save go by this as well.
		entity.networkEntityScale = true;
		return true;
	}

	/// <summary>
	/// Has the game of every player make it anew. What doesn't move by itself is drawn together with what is around it, so it would be left where it
	/// was. The same goes for another skin or size, which they only look at in the beginning.
	/// </summary>
	public static void Rebuild(BaseEntity entity)
	{
		var subscribers = entity.net?.group?.subscribers;
		if (subscribers == null)
		{
			return;
		}
		for (int i = 0; i < subscribers.Count; i++)
		{
			// It takes what is on it along.
			entity.DestroyOnClient(subscribers[i]);
		}
		Send(entity);
	}

	private static void Send(BaseEntity entity)
	{
		entity.SendNetworkUpdateImmediate();
		for (int i = 0; i < entity.children.Count; i++)
		{
			if (entity.children[i].IsValid())
			{
				Send(entity.children[i]);
			}
		}
	}

	/// <summary>What is fixed keeps standing where it was put, also in the air. Else the game would let it collapse with the next change around it.</summary>
	public static void KeepUp(BaseEntity entity)
	{
		if (entity is StabilityEntity stable)
		{
			stable.grounded = true;
		}
	}

	private static void MovePlayer(BasePlayer player, Parts parts, Vector3 position, Quaternion rotation, bool isFinal)
	{
		if (parts.HasFlag(Parts.Position))
		{
			player.EnsureDismounted();
			if (player.HasParent())
			{
				player.SetParent(null, true);
			}
			if (player.TryGetComponent<BaseNavigator>(out var navigator) && navigator.Agent != null)
			{
				navigator.Warp(position);
			}
			if (player.IsConnected)
			{
				player.Teleport(position);
			}
			else
			{
				player.MovePosition(position);
			}
		}
		if (parts.HasFlag(Parts.Rotation))
		{
			player.OverrideViewAngles(new Vector3(0f, rotation.eulerAngles.y, 0f));
			if (player.IsConnected)
			{
				// Their own game says where they look.
				player.ClientRPC(RpcTarget.Player("ForceViewAnglesTo", player), Quaternion.Euler(player.viewAngles) * Vector3.forward);
			}
		}
		Tell(player);
		if (isFinal)
		{
			player.SendNetworkUpdate();
		}
	}

	/// <summary>Tells the server and the players around where it is now.</summary>
	private static void Tell(BaseEntity entity)
	{
		entity.TransformChanged();
		// The game does this by itself for what usually moves.
		if (!entity.ShouldUpdateNetworkPosition())
		{
			entity.SendNetworkUpdate_Position();
		}
		entity.transform.hasChanged = false;
		entity.UpdateNetworkGroup();
	}

	private static void Settle(BaseEntity entity, bool isResized)
	{
		KeepUp(entity);
		if (entity is BuildingBlock block)
		{
			BuildingManager.server.RefreshBuildingBlock(block);
		}
		for (int i = 0; i < entity.children.Count; i++)
		{
			if (entity.children[i].IsValid())
			{
				BaseEntity.Query.Server.Move(entity.children[i]);
			}
		}
		if (isResized || !entity.ShouldUpdateNetworkPosition())
		{
			Rebuild(entity);
		}
		else
		{
			entity.SendNetworkUpdate();
		}
	}

	/// <summary>Or it falls out of the hand of whoever drags it.</summary>
	private static void Hold(BaseEntity entity)
	{
		var until = Time.realtimeSinceStartup + LetGoAfter;
		for (int i = 0; i < held.Count; i++)
		{
			if (held[i].entity == entity)
			{
				held[i] = held[i] with { until = until };
				return;
			}
		}
		entity.TryGetComponent<Rigidbody>(out var body);
		held.Add(new Held { entity = entity, body = body, wasKinematic = body != null && body.isKinematic, until = until });
		if (body != null)
		{
			body.isKinematic = true;
		}
	}

	private static void LetGo(int index)
	{
		if (index < 0)
		{
			return;
		}
		var (entity, body, wasKinematic) = (held[index].entity, held[index].body, held[index].wasKinematic);
		held.RemoveAt(index);
		if (body == null || !entity.IsValid())
		{
			return;
		}
		body.isKinematic = wasKinematic;
		if (!wasKinematic)
		{
			body.WakeUp();
		}
		if (entity is BaseBoat boat)
		{
			boat.OnServerWake();
		}
	}
}
