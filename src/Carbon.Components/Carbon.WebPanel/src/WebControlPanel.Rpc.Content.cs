using Facepunch;

namespace Carbon;

/// <summary>
/// What players made: signs, photos, recordings, sculptures, firework patterns and names of vending machines.
/// </summary>
public static partial class WebControlPanel
{
	/// <summary>Newest first. The kinds are a mask of <see cref="UGCType"/>, the filter a player, a prefab, a net ID or what a vending machine is called.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ContentView)]
	private static void RPC_SearchContent(BridgeRead read)
	{
		var kinds = read.Int32();
		var filter = read.String().Trim();
		var offset = Math.Max(read.Int32(), 0);
		var count = read.Int32().Clamp(1, 200);

		using var found = Pool.Get<PooledList<BaseEntity>>();
		var editors = Pool.Get<Dictionary<ulong, bool>>();
		var values = BaseNetworkable.serverEntities.entityList.Values;
		for (int i = 0; i < values.Count; i++)
		{
			if (values[i] is IUGCBrowserEntity content && values[i] is BaseEntity entity &&
			    entity.IsValid() && !entity.IsDestroyed &&
			    (kinds & (1 << (int)content.ContentType)) != 0 &&
			    HasContent(content) && MatchesContent(entity, content, filter, editors))
			{
				found.Add(entity);
			}
		}
		Pool.FreeUnmanaged(ref editors);
		found.Sort(static (x, y) => y.net.ID.Value.CompareTo(x.net.ID.Value));

		var write = StartRpcResponse();
		var end = (int)Math.Min((long)offset + count, found.Count);
		write.WriteObject(found.Count);
		write.WriteObject(Math.Max(end - offset, 0));
		for (int i = offset; i < end; i++)
		{
			new ContentInfo(found[i], (IUGCBrowserEntity)found[i]).Serialize(write);
		}
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>One file of an entity, by its checksum. Empty when it's gone by now.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ContentView)]
	private static void RPC_LoadContent(BridgeRead read)
	{
		var id = new NetworkableId(read.UInt64());
		var crc = read.UInt32();
		var data = Array.Empty<byte>();
		// Only what players made: other files in there belong to plugins
		if (BaseNetworkable.serverEntities.Find(id) is IUGCBrowserEntity content && content.GetContentCRCs is { } crcs && crcs.Contains(crc))
		{
			var parts = Pool.Get<Dictionary<ulong, uint>>();
			FileStorage.server.GetCrcs(id, parts);
			foreach (var part in parts)
			{
				if (part.Value == crc)
				{
					data = FileStorage.server.Get(id, part.Key, crc) ?? data;
					break;
				}
			}
			Pool.FreeUnmanaged(ref parts);
		}
		var write = StartRpcResponse();
		write.WriteObject(data.Length);
		write.WriteObject(data);
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>The stars of a firework pattern, which isn't a file.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ContentView)]
	private static void RPC_LoadFireworkPattern(BridgeRead read)
	{
		var stars = (BaseNetworkable.serverEntities.Find(new NetworkableId(read.UInt64())) as PatternFirework)?.Design?.stars;
		var write = StartRpcResponse();
		write.WriteObject(stars?.Count ?? 0);
		for (int i = 0; i < (stars?.Count ?? 0); i++)
		{
			write.WriteObject(stars[i].position.x);
			write.WriteObject(stars[i].position.y);
			write.WriteObject(stars[i].color.r);
			write.WriteObject(stars[i].color.g);
			write.WriteObject(stars[i].color.b);
		}
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Answers with whether it's gone. The entity itself stays.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ContentEdit)]
	private static void RPC_ClearContent(BridgeRead read)
	{
		var content = BaseNetworkable.serverEntities.Find(new NetworkableId(read.UInt64())) as IUGCBrowserEntity;
		content?.ClearContent();
		RpcResponse(read, content != null);
	}

	private const double ClearContentMsPerFrame = 4;

	/// <summary>Everything a player had a hand in. Answers with how many there were.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ContentEdit)]
	private static void RPC_ClearPlayerContent(BridgeRead read)
	{
		AnswerWhenDone(read, ClearContentOf(read.UInt64()), (write, count) => write.WriteObject(count));
	}

	/// <summary>Each one changes the database, so it takes several frames.</summary>
	private static async Task<int> ClearContentOf(ulong steamId)
	{
		if (steamId == 0)
		{
			return 0;
		}
		using var found = Pool.Get<PooledList<BaseNetworkable>>();
		var values = BaseNetworkable.serverEntities.entityList.Values;
		for (int i = 0; i < values.Count; i++)
		{
			if (values[i] is IUGCBrowserEntity content && values[i].IsValid() && HasContent(content) && content.EditingHistory.Contains(steamId))
			{
				found.Add(values[i]);
			}
		}
		var budget = new FrameBudget(ClearContentMsPerFrame);
		for (int i = 0; i < found.Count; i++)
		{
			if (budget.IsSpent)
			{
				await NextFrame();
				budget.Restart();
			}
			if (found[i].IsValid() && !found[i].IsDestroyed)
			{
				((IUGCBrowserEntity)found[i]).ClearContent();
			}
		}
		return found.Count;
	}

	private static bool HasContent(IUGCBrowserEntity content)
	{
		if (content.ContentType == UGCType.VendingMachine)
		{
			// The game's own shops and the name every new machine has aren't by players
			return content is not NPCVendingMachine && content.ContentString is not (null or "" or "A Shop");
		}
		return content.GetContentCRCs is { } crcs && Array.Exists(crcs, static x => x != 0);
	}

	/// <param name="editors">Which players match, for those it looked at already. Their names can come from the database.</param>
	private static bool MatchesContent(BaseEntity entity, IUGCBrowserEntity content, string filter, Dictionary<ulong, bool> editors)
	{
		const CompareOptions comparison = CompareOptions.OrdinalIgnoreCase;
		if (filter.Length == 0 ||
		    entity.ShortPrefabName.Contains(filter, comparison) ||
		    (ulong.TryParse(filter, out var id) && entity.net.ID.Value == id) ||
		    (content.ContentString ?? "").Contains(filter, comparison))
		{
			return true;
		}
		foreach (var editor in content.EditingHistory)
		{
			if (!editors.TryGetValue(editor, out var isMatch))
			{
				editors[editor] = isMatch = editor.ToString() == filter || GetPlayerName(editor).Contains(filter, comparison);
			}
			if (isMatch)
			{
				return true;
			}
		}
		return false;
	}

	private static string GetPlayerName(ulong steamId)
	{
		return BasePlayer.FindAwakeOrSleepingByID(steamId)?.displayName ?? ServerMgr.Instance.persistance.GetPlayerName(steamId) ?? "";
	}

	public struct ContentInfo(BaseEntity entity, IUGCBrowserEntity content)
	{
		private ulong netId = entity.net.ID.Value;
		private int kind = (int)content.ContentType;
		private string shortName = entity.ShortPrefabName;
		private ulong owner = entity.OwnerID;
		private Vector3 position = entity.ServerPosition;
		private string text = content.ContentString ?? "";
		private uint[] files = content.GetContentCRCs ?? [];
		private List<ulong> editors = content.EditingHistory;

		public void Serialize(BridgeWrite write)
		{
			write.WriteObject(netId);
			write.WriteObject(kind);
			write.WriteObject(shortName);
			write.WriteObject(owner);
			write.WriteObject(position);
			write.WriteObject(text);
			write.WriteObject(files.Length);
			for (int i = 0; i < files.Length; i++)
			{
				write.WriteObject(files[i]);
			}
			write.WriteObject(editors.Count);
			for (int i = 0; i < editors.Count; i++)
			{
				write.WriteObject(editors[i]);
				write.WriteObject(GetPlayerName(editors[i]));
			}
		}
	}
}
