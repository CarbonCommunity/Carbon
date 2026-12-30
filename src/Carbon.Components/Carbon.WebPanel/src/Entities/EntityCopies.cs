using ConVar;
using ProtoBuf;

namespace Carbon;

/// <summary>Entities with all that is in and on them, packed the way the game copies and pastes. For another one of the same, or to bring back what was removed.</summary>
internal static class EntityCopies
{
	/// <summary>How many removed things can come back, and how large they may be together. A boat with everything on it is some hundred kilobytes.</summary>
	private const int MostKept = 200;
	private const int MostBytes = 16 * 1024 * 1024;

	private sealed class Removed
	{
		public int number;
		public byte[] packed;
		public Vector3 position;
		public Quaternion rotation;
	}

	private static readonly List<Removed> kept = [];
	private static int lastNumber;

	/// <summary>Null when the game doesn't save such an entity, or it can't be made again.</summary>
	public static byte[] Pack(BaseEntity entity)
	{
		if (!entity.enableSaving || entity is BasePlayer { IsNpc: false } || entity is PointEntity or RelationshipManager || entity.HasParent())
		{
			return null;
		}
		return CopyPaste.BuildCopyPasteBytes([entity], entity.transform.position, entity.transform.rotation, null);
	}

	/// <summary>Null when nothing came of it.</summary>
	public static BaseEntity Paste(byte[] packed, Vector3 position, Quaternion rotation)
	{
		using var info = CopyPasteEntityInfo.Deserialize(packed);
		var options = new CopyPaste.PasteOptions
		{
			Resources = true,
			NPCs = true,
			Vehicles = true,
			Deployables = true,
			Origin = position,
			PlayerRotation = rotation
		};
		var pasted = CopyPaste.PasteEntities(info, options, 0);
		for (int i = 0; i < pasted.Count; i++)
		{
			EntityMover.KeepUp(pasted[i]);
		}
		// The first one is what all others are on.
		return pasted.Count > 0 && pasted[0].IsValid() && !pasted[0].IsDestroyed ? pasted[0] : null;
	}

	/// <summary>Remembers one that is about to be removed. The number brings it back, 0 when it can't.</summary>
	public static int Keep(BaseEntity entity)
	{
		var packed = Pack(entity);
		if (packed == null || packed.Length > MostBytes)
		{
			return 0;
		}
		kept.Add(new Removed { number = ++lastNumber, packed = packed, position = entity.transform.position, rotation = entity.transform.rotation });
		var bytes = kept.Sum(x => x.packed.Length);
		while (kept.Count > MostKept || bytes > MostBytes)
		{
			bytes -= kept[0].packed.Length;
			kept.RemoveAt(0);
		}
		return lastNumber;
	}

	/// <summary>Null when it was too long ago, or came back already.</summary>
	public static BaseEntity BringBack(int number)
	{
		var index = kept.FindIndex(x => x.number == number);
		if (index < 0)
		{
			return null;
		}
		var removed = kept[index];
		kept.RemoveAt(index);
		return Paste(removed.packed, removed.position, removed.rotation);
	}

	public static void Forget()
	{
		kept.Clear();
	}
}
