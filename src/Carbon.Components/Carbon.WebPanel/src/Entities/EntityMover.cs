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
		/// <summary>At any time since they took it. Where they let go it often has that size already.</summary>
		public bool isResized;
		public float until;
	}

	private static readonly List<Held> held = [];

	/// <summary>Lets go of what nobody drags anymore.</summary>
	public static void Frame()
	{
		for (int i = held.Count - 1; i >= 0; i--)
		{
			var (entity, isResized) = (held[i].entity, held[i].isResized);
			var isValid = entity.IsValid();
			if (isValid && held[i].until >= Time.realtimeSinceStartup)
			{
				continue;
			}
			LetGo(i);
			if (isValid)
			{
				Settle(entity, isResized);
				EntitySupport.Check([entity]);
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

	public static bool IsHeld(BaseEntity entity)
	{
		for (int i = 0; i < held.Count; i++)
		{
			if (held[i].entity == entity)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>Answers with what is wrong, or nothing. Those that stay there need a look at what holds them, see <see cref="EntitySupport.Check(List{BaseEntity})"/>.</summary>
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
		var index = Hold(entity);
		if (parts.HasFlag(Parts.Scale) && SetScale(entity, scale))
		{
			held[index] = held[index] with { isResized = true };
		}
		if (parts.HasFlag(Parts.Position) && entity.TryGetComponent<BaseNavigator>(out var navigator) && navigator.Agent != null)
		{
			navigator.Warp(position);
		}
		entity.transform.SetPositionAndRotation(position, parts.HasFlag(Parts.Rotation) ? rotation : entity.transform.rotation);
		Tell(entity);
		if (isFinal)
		{
			var isResized = held[index].isResized;
			LetGo(index);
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
		if (float.IsNaN(scale))
		{
			return false;
		}
		// Ores and logs have a size of their own that nobody is told of.
		var isKnown = entity.networkEntityScale || Mathf.Approximately(scale, 1f);
		if (isKnown && Mathf.Abs(transform.localScale.x - scale) < 0.0001f)
		{
			return false;
		}
		transform.localScale = Vector3.one * scale;
		if (entity is SphereEntity sphere)
		{
			// Players go by this instead, and it would grow back to it.
			sphere.currentRadius = sphere.lerpRadius = scale;
		}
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
		// Null where no player has been so far. The live map has to hear of it all the same.
		var subscribers = entity.net?.group?.subscribers;
		for (int i = 0; subscribers != null && i < subscribers.Count; i++)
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
	private static int Hold(BaseEntity entity)
	{
		var until = Time.realtimeSinceStartup + LetGoAfter;
		for (int i = 0; i < held.Count; i++)
		{
			if (held[i].entity == entity)
			{
				held[i] = held[i] with { until = until };
				return i;
			}
		}
		entity.TryGetComponent<Rigidbody>(out var body);
		held.Add(new Held { entity = entity, body = body, wasKinematic = body != null && body.isKinematic, until = until });
		if (body != null)
		{
			body.isKinematic = true;
		}
		return held.Count - 1;
	}

	private static void LetGo(int index)
	{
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
