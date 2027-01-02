using Facepunch;

namespace Carbon;

internal static partial class LiveWorld
{
	private static void WritePerson(BasePlayer player, ulong id, Vector3 position, bool isHuman)
	{
		if (!walkers.TryGetValue(id, out var walker))
		{
			walkers[id] = walker = Pool.Get<Walker>();
		}
		walker.Player = player;
		walker.IsShown = true;
		walker.Position = position;
		WritePose(walker);

		record.WriteText(player.displayName);
		record.Write(isHuman ? (ulong)player.userID : 0ul);
		var held = player.GetActiveItem()?.info;
		if (held != null)
		{
			recordItems.Add(held);
		}
		record.Write(held != null ? held.itemid : 0);

		WriteWorn(player.inventory != null ? player.inventory.containerWear?.itemList : null);
	}

	/// <summary>The dead lie there as someone who doesn't move.</summary>
	private static void WriteBody(PlayerCorpse corpse, float yaw, bool isHuman)
	{
		record.Write(0u);
		record.Write(ToHundredths(yaw));
		record.Write(ToHundredths(0f));
		record.WriteText(corpse.playerName);
		record.Write(isHuman ? corpse.playerSteamID : 0ul);
		record.Write(0);
		// What they carried, what they wore and what was in their belt.
		WriteWorn(corpse.containers is { Length: > 1 } containers ? containers[1]?.itemList : null);
	}

	private static void WriteWorn(List<Item> worn)
	{
		var count = Math.Min(worn?.Count ?? 0, byte.MaxValue);
		record.Write((byte)count);
		for (int i = 0; i < count; i++)
		{
			recordItems.Add(worn[i].info);
			record.Write(worn[i].info.itemid);
		}
	}

	private static void WritePose(Walker walker)
	{
		walker.Angles = walker.Player.viewAngles;
		walker.State = GetState(walker.Player);
		record.Write((uint)walker.State);
		record.Write(ToHundredths(walker.Angles.y));
		record.Write(ToHundredths(walker.Angles.x));
	}

	/// <summary>How someone moves comes from their game, but not that they sleep.</summary>
	private static int GetState(BasePlayer player)
	{
		var state = player.modelState?.flags ?? 0;
		return player.IsSleeping() ? state | (int)ModelState.Flag.Sleeping : state;
	}

	private static short ToHundredths(float degrees)
	{
		return (short)(Mathf.DeltaAngle(0f, degrees) * 100f);
	}

	private static void SendWalkers()
	{
		foreach (var (id, walker) in walkers)
		{
			var player = walker.Player;
			if (player == null || player.IsDestroyed || !TryGetCell(player, out var cell))
			{
				goneWalkers.Add(id);
				continue;
			}
			if (IsHidden(player))
			{
				if (walker.IsShown)
				{
					walker.IsShown = false;
					SendGone(id, LiveEnd.Left, cell.Views);
				}
				continue;
			}
			if (!walker.IsShown)
			{
				// Not in here, as that would change what this goes through.
				Note(player, isWhole: true);
				continue;
			}
			var position = player.transform.position;
			var angles = player.viewAngles;
			if (position == walker.Position && angles == walker.Angles && GetState(player) == walker.State)
			{
				continue;
			}
			walker.Position = position;
			StartRecord(LiveRecord.Walked);
			record.Write(id);
			record.Write(position);
			WritePose(walker);
			SendRecord(player.userID.IsSteamId() ? cell.Views & GetPlayerViews() : cell.Views);
		}
		for (int i = 0; i < goneWalkers.Count; i++)
		{
			walkers.Remove(goneWalkers[i], out var walker);
			Pool.Free(ref walker);
		}
		goneWalkers.Clear();
	}

	private static void SendHappenings()
	{
		for (int i = 0; i < happenings.Count; i++)
		{
			var happening = happenings[i];
			StartRecord(LiveRecord.Effect);
			recordLooks.Add(LiveLook.OfPart(happening.Look));
			record.Write(happening.Look);
			record.Write(happening.Type);
			record.Write(happening.Entity);
			record.Write(happening.Position);
			record.Write(happening.Normal);
			record.Write(happening.Scale);
			record.Write(happening.Number);
			SendRecord(happening.Views);
		}
		happenings.Clear();
	}

	private static void SendActs()
	{
		for (int i = 0; i < acts.Count; i++)
		{
			var act = acts[i];
			StartRecord(LiveRecord.Acted);
			record.Write(act.Id);
			record.Write(act.Animation);
			SendRecord(act.Views);
		}
		acts.Clear();
	}

	private static void SendVoices()
	{
		for (int i = 0; i < spoken.Count; i++)
		{
			var voice = spoken[i];
			StartRecord(LiveRecord.Voice);
			record.Write(voice.Id);
			record.Write((ushort)voice.Length);
			record.Append(voices, voice.Start, voice.Length);
			SendRecord(voice.Views);
		}
		spoken.Clear();
		voices.Length = 0;
	}
}
