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

		var worn = player.inventory != null ? player.inventory.containerWear?.itemList : null;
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
		walker.State = walker.Player.modelState?.flags ?? 0;
		record.Write((uint)walker.State);
		record.Write(ToHundredths(walker.Angles.y));
		record.Write(ToHundredths(walker.Angles.x));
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
			if (position == walker.Position && angles == walker.Angles && (player.modelState?.flags ?? 0) == walker.State)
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
}
