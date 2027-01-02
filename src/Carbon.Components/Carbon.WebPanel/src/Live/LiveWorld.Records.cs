namespace Carbon;

internal static partial class LiveWorld
{
	/// <summary>To those in <paramref name="to"/> who aren't behind.</summary>
	private static void SendRecord(uint to)
	{
		for (int i = 0; i < MaxViews; i++)
		{
			var view = views[i];
			if (view == null || (to & view.Bit) == 0 || view.IsBehind)
			{
				continue;
			}
			for (int l = 0; l < recordLooks.Count; l++)
			{
				view.Introduce(recordLooks[l]);
			}
			for (int l = 0; l < recordItems.Count; l++)
			{
				view.Introduce(recordItems[l]);
			}
			view.Add(record);
		}
	}

	private static void StartRecord(LiveRecord kind)
	{
		recordLooks.Clear();
		recordItems.Clear();
		record.Length = 0;
		record.Write((byte)kind);
	}

	private static void SendDepartures()
	{
		for (int i = 0; i < departures.Count; i++)
		{
			var departure = departures[i];
			if (!cells.TryGetValue(departure.Cell, out var cell))
			{
				continue;
			}
			var to = cell.Views;
			if (departure.End == LiveEnd.Left && BaseNetworkable.serverEntities.Find(new(departure.Id)) is BaseEntity entity && TryGetCell(entity, out var other))
			{
				to &= ~other.Views;
			}
			SendGone(departure.Id, departure.End, to);
		}
		departures.Clear();
	}

	private static void SendGone(ulong id, LiveEnd end, uint to)
	{
		if (to == 0)
		{
			return;
		}
		StartRecord(LiveRecord.Gone);
		record.Write(id);
		record.Write((byte)end);
		SendRecord(to);
	}

	private static void SendChange(Change change)
	{
		var entity = change.Entity;
		if (entity == null || entity.IsDestroyed || !TryGetCell(entity, out var cell))
		{
			return;
		}
		if (change.IsWhole || entity.HasParent())
		{
			WriteEntity(entity, entity.net.group.ID, cell.Views);
			return;
		}
		// Those get compared, see SendWalkers.
		if (entity is BasePlayer || LiveLook.Of(entity).Kind == LiveKind.Hidden || IsHidden(entity))
		{
			return;
		}
		StartRecord(LiveRecord.Moved);
		record.Write(entity.net.ID.Value);
		var transform = entity.transform;
		record.Write(transform.position);
		record.WriteRotation(transform.rotation);
		SendRecord(cell.Views);
	}

	/// <summary>Plugins and the game hide players this way, and some entities.</summary>
	private static bool IsHidden(BaseEntity entity)
	{
		return entity.limitNetworking || entity is BasePlayer { isInvisible: true };
	}

	/// <summary>Everything the panel needs to show it, to the views in <paramref name="to"/>.</summary>
	public static void WriteEntity(BaseEntity entity, uint cell, uint to)
	{
		var look = LiveLook.Of(entity);
		if (look.Kind == LiveKind.Hidden)
		{
			return;
		}
		var id = entity.net.ID.Value;
		var player = entity as BasePlayer;
		var corpse = entity as PlayerCorpse;
		var block = entity as BuildingBlock;
		var isHuman = player is not null ? player.userID.IsSteamId() : corpse is not null && corpse.playerSteamID.IsSteamId();
		if (isHuman)
		{
			to &= GetPlayerViews();
		}
		if (to == 0)
		{
			return;
		}
		if (IsHidden(entity))
		{
			SendGone(id, LiveEnd.Left, to);
			return;
		}
		var parent = entity.GetParentEntity();
		if (parent is BasePlayer && player is null)
		{
			// What they carry.
			return;
		}

		// What is shown of a building block is the prefab of its skin already.
		var skin = block is null ? EntityValues.SkinOf(entity) : 0;
		if (skin != 0)
		{
			StartRecord(LiveRecord.Skin);
			record.Write(skin);
			record.Write((byte)LiveRecord.Entity);
		}
		else
		{
			StartRecord(LiveRecord.Entity);
		}
		recordLooks.Add(look);
		var shown = GetShownLook(entity, look);
		if (shown != look)
		{
			recordLooks.Add(shown);
		}
		var hasParent = parent != null && parent.net != null;
		var scale = entity.networkEntityScale || entity is SphereEntity ? entity.transform.localScale.x : 1f;
		var bits = LiveBits.None;
		if (hasParent)
		{
			bits |= LiveBits.HasParent;
		}
		if (scale != 1f)
		{
			bits |= LiveBits.HasScale;
		}
		if (player is not null)
		{
			bits |= LiveBits.IsPerson;
			if (player.IsDead())
			{
				bits |= LiveBits.IsDead;
			}
			if (player.IsWounded())
			{
				bits |= LiveBits.IsWounded;
			}
		}
		else if (corpse is not null)
		{
			bits |= LiveBits.IsPerson | LiveBits.IsDead;
		}

		if (block is not null && (block.modelState != 0 || block.colorId != 0))
		{
			bits |= LiveBits.IsBlock;
		}
		if (block is not null && block.HasWallpaper())
		{
			bits |= LiveBits.HasWallpaper;
		}
		var health = look.Kind == LiveKind.Vehicle ? ToShare(entity.Health(), entity.MaxHealth()) : byte.MaxValue;
		if (health != byte.MaxValue)
		{
			bits |= LiveBits.IsDamaged;
		}

		record.Write(id);
		record.Write(cell);
		record.Write(look.Id);
		record.Write(shown.Id);
		record.Write((byte)bits);
		record.Write((uint)entity.flags);
		var transform = entity.transform;
		var position = transform.position;
		var rotation = transform.rotation;
		record.Write(position);
		record.WriteRotation(rotation);
		if (hasParent)
		{
			var other = parent.transform;
			record.Write(parent.net.ID.Value);
			record.Write(other.InverseTransformPoint(position));
			record.WriteRotation(Quaternion.Inverse(other.rotation) * rotation);
		}
		if (scale != 1f)
		{
			record.Write(scale);
		}
		if (player is not null)
		{
			WritePerson(player, id, position, isHuman);
		}
		else if (corpse is not null)
		{
			WriteBody(corpse, rotation.eulerAngles.y, isHuman);
		}
		if ((bits & LiveBits.IsBlock) != 0)
		{
			record.Write(block.modelState);
			record.Write(block.colorId);
		}
		if ((bits & LiveBits.HasWallpaper) != 0)
		{
			record.Write(block.wallpaperID);
			record.Write(block.wallpaperRotation);
			record.Write(block.wallpaperID2);
			record.Write(block.wallpaperRotation2);
		}
		if ((bits & LiveBits.IsDamaged) != 0)
		{
			record.Write(health);
			WriteWeakSpots(entity as PatrolHelicopter);
		}
		SendRecord(to);
	}

	/// <summary>How much is left, 255 for all. Only what has nothing left is 0.</summary>
	private static byte ToShare(float health, float most)
	{
		return most > 0f ? (byte)Mathf.CeilToInt(Mathf.Clamp01(health / most) * byte.MaxValue) : byte.MaxValue;
	}

	private static void WriteWeakSpots(PatrolHelicopter helicopter)
	{
		var spots = helicopter?.weakspots;
		var count = Math.Min(spots?.Length ?? 0, byte.MaxValue);
		record.Write((byte)count);
		for (int i = 0; i < count; i++)
		{
			record.Write(ToShare(spots[i].health, spots[i].maxHealth));
		}
	}

	/// <summary>A wall has another prefab for each grade and skin, and a dropped item has the one of the item.</summary>
	private static LiveLook GetShownLook(BaseEntity entity, LiveLook look)
	{
		var id = entity switch
		{
			BuildingBlock block => block.currentGrade?.skinObject is { isValid: true } skin ? skin.resourceID : 0,
			WorldItem { item: not null } dropped => dropped.item.GetWorldModel() is { isValid: true } model ? model.resourceID : 0,
			_ => 0u
		};
		return id == 0 || id == look.Id ? look : LiveLook.OfPart(id, look.Kind, look.Bounds);
	}
}
