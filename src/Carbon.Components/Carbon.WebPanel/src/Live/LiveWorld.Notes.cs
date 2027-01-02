using Group = Network.Visibility.Group;

namespace Carbon;

/// <summary>What the game tells, see <see cref="LivePatches"/>. Nothing but notes, as this runs in the middle of its work.</summary>
internal static partial class LiveWorld
{
	private static bool TryGetCell(BaseNetworkable entity, out Cell cell)
	{
		cell = null;
		var group = entity.net?.group;
		return group != null && cells.TryGetValue(group.ID, out cell);
	}

	private static bool IsWatching => viewCount > 0 && Environment.CurrentManagedThreadId == mainThread;

	public static void OnChanged(BaseNetworkable thing, bool isWhole)
	{
		if (IsWatching && TryGetCell(thing, out _) && !thing.IsDestroyed)
		{
			Note(thing, isWhole);
		}
	}

	public static void OnCellChanged(BaseNetworkable thing, Group old)
	{
		// Whatever gets destroyed was noted by OnEnded already.
		if (!IsWatching || thing.net == null || thing.IsDestroyed)
		{
			return;
		}
		if (old != null && cells.ContainsKey(old.ID))
		{
			departures.Add(new() { Id = thing.net.ID.Value, Cell = old.ID, End = LiveEnd.Left });
		}
		if (TryGetCell(thing, out _))
		{
			Note(thing, isWhole: true);
		}
	}

	public static void OnEnded(BaseNetworkable thing, byte mode)
	{
		if (IsWatching && TryGetCell(thing, out _))
		{
			departures.Add(new()
			{
				Id = thing.net.ID.Value,
				Cell = thing.net.group.ID,
				End = mode == (byte)BaseNetworkable.DestroyMode.Gib ? LiveEnd.Destroyed : LiveEnd.Removed
			});
		}
	}

	private static void Note(BaseNetworkable thing, bool isWhole)
	{
		var id = thing.net.ID.Value;
		if (changed.TryGetValue(id, out var known))
		{
			if (known.IsWhole || !isWhole)
			{
				return;
			}
		}
		else if (thing is not BaseEntity)
		{
			return;
		}
		changed[id] = new() { Entity = (BaseEntity)thing, IsWhole = isWhole };
	}

	public static void OnEffect(Effect effect)
	{
		// Those for certain players only are copies of others, and whoever is invisible stays that.
		if (!IsWatching || happenings.Count >= MaxEffects || effect.pooledstringid == 0 || effect.targets != null || effect.invisibleInstigator is not null)
		{
			return;
		}
		var place = effect.origin;
		var normal = effect.normal;
		var seen = 0u;
		if (effect.entity.IsValid)
		{
			if (BaseNetworkable.serverEntities.Find(effect.entity) is not BaseEntity entity || !TryGetCell(entity, out var cell) || IsHidden(entity))
			{
				return;
			}
			seen = cell.Views;
			var at = entity.transform;
			if (effect.bone == StringPool.closest)
			{
				place = at.position;
			}
			else
			{
				var bone = effect.bone == 0 ? null : entity.FindBone(StringPool.Get(effect.bone));
				if (bone != null)
				{
					at = bone;
				}
				place = at.TransformPoint(place);
				normal = at.TransformDirection(normal);
			}
		}
		else
		{
			foreach (var view in views)
			{
				if (view != null && (effect.broadcast || (view.Place - place).sqrMagnitude < view.Radius * view.Radius))
				{
					seen |= view.Bit;
				}
			}
		}
		if (effect.source.IsSteamId())
		{
			seen &= GetPlayerViews();
		}
		if (seen == 0)
		{
			return;
		}
		happenings.Add(new()
		{
			Look = effect.pooledstringid,
			Type = (byte)effect.type,
			Entity = effect.entity.Value,
			Position = place,
			Normal = normal,
			Scale = effect.scale,
			Number = effect.number,
			Views = seen
		});
	}

	/// <summary><paramref name="animation"/> is the hash of its name, or 0 when the last one is interrupted.</summary>
	public static void OnActed(BaseEntity entity, uint animation)
	{
		if (!IsWatching || acts.Count >= MaxActs || entity == null || !TryGetCell(entity, out var cell) || LiveLook.Of(entity).Kind != LiveKind.Animal || IsHidden(entity))
		{
			return;
		}
		acts.Add(new() { Id = entity.net.ID.Value, Animation = animation, Views = cell.Views });
	}

	/// <summary><paramref name="data"/> is only there for as long as this runs.</summary>
	public static void OnVoice(BasePlayer player, ReadOnlySpan<byte> data)
	{
		if (!IsWatching || data.Length == 0 || data.Length > ushort.MaxValue || voices.Length + data.Length > MaxVoiceBytes || !TryGetCell(player, out var cell) || IsHidden(player))
		{
			return;
		}
		var hearing = cell.Views & GetHearingViews();
		if (hearing == 0)
		{
			return;
		}
		spoken.Add(new() { Id = player.net.ID.Value, Start = voices.Length, Length = data.Length, Views = hearing });
		voices.Write(data);
	}

	private static uint GetHearingViews()
	{
		var result = 0u;
		foreach (var view in views)
		{
			if (view is { MayHear: true })
			{
				result |= view.Bit;
			}
		}
		return result;
	}

	/// <summary>Those that may see players.</summary>
	private static uint GetPlayerViews()
	{
		var result = 0u;
		foreach (var view in views)
		{
			if (view is { MaySeePlayers: true })
			{
				result |= view.Bit;
			}
		}
		return result;
	}
}
