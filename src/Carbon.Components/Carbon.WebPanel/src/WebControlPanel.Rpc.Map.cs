using System.IO.Compression;
using Facepunch;
using ProtoBuf;

namespace Carbon;

public static partial class WebControlPanel
{
	/// <summary>Not valid until the picture is drawn, which happens in the background.</summary>
	public static MapInfo MAPINFO_CACHE;

	private const int MaxMapEntityTypes = 16;

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapView)]
	private static void RPC_LoadMapInfo(BridgeRead read)
	{
		if (mapPicture != null)
		{
			AnswerWithMessage(read, mapPicture);
		}
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapEntities)]
	private static void RPC_RequestMapEntities(BridgeRead read)
	{
		if (!MAPINFO_CACHE.IsValid())
		{
			return;
		}
		var typeCount = Math.Min(read.Int32(), MaxMapEntityTypes);
		using var entities = Pool.Get<PooledList<MapEntity>>();
		var hasPlayerViewAccess = Account.HasPermission(read.Connection, PermissionTypes.PlayersView);
		var hasActive = false;
		var hasSleeping = false;
		for (int i = 0; i < typeCount; i++)
		{
			switch ((MapEntity.Types)read.Int32())
			{
				case MapEntity.Types.ActivePlayers when hasPlayerViewAccess && !hasActive:
					hasActive = true;
					AddMapPlayers(entities, BasePlayer.activePlayerList, MapEntity.Types.ActivePlayers);
					break;
				case MapEntity.Types.SleepingPlayers when hasPlayerViewAccess && !hasSleeping:
					hasSleeping = true;
					AddMapPlayers(entities, BasePlayer.sleepingPlayerList, MapEntity.Types.SleepingPlayers);
					break;
			}
		}

		var write = StartRpcResponse();
		write.WriteObject(entities.Count);
		for (int i = 0; i < entities.Count; i++)
		{
			entities[i].Serialize(write);
		}
		write.WriteObject(TOD_Sky.Instance != null ? TOD_Sky.Instance.Cycle.Hour : 0f);
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Whoever is still asleep after connecting is in both lists, and counts as active.</summary>
	private static void AddMapPlayers(List<MapEntity> entities, ListHashSet<BasePlayer> players, MapEntity.Types type)
	{
		var isActive = type == MapEntity.Types.ActivePlayers;
		for (int i = 0; i < players.Count; i++)
		{
			var player = players[i];
			if (player.IsValid() && player.IsConnected == isActive && player.userID.IsSteamId())
			{
				entities.Add(new MapEntity(player, type));
			}
		}
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapTerrain)]
	private static void RPC_LoadTerrain(BridgeRead read)
	{
		AnswerWithMessage(read, PackHeights());
	}

	private static async Task<byte[]> PackHeights()
	{
		var rpc = Vault.Pool.Get(nameof(RPC_LoadTerrain));
		var worldSize = (int)World.Size;
		var bottom = TerrainMeta.Position.y;
		var height = TerrainMeta.Size.y;
		var map = await GetTerrainMap(TerrainMapKinds.Height);
		return await mapWork.Run(() =>
		{
			const int start = 7 * sizeof(int);
			var data = new byte[start + map.RawLength];
			using var writer = new BinaryWriter(new MemoryStream(data));
			WriteAnswerStart(writer, rpc);
			writer.Write(map.Resolution);
			writer.Write(worldSize);
			writer.Write(bottom);
			writer.Write(height);
			writer.Write(map.RawLength);
			using var gzip = new GZipStream(new MemoryStream(map.Message, map.DataAt, map.Message.Length - map.DataAt), CompressionMode.Decompress);
			for (int at = start, read; at < data.Length && (read = gzip.Read(data, at, Math.Min(TerrainPartSize, data.Length - at))) > 0; at += read)
			{
			}
			return data;
		});
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapData)]
	private static void RPC_LoadMap(BridgeRead read)
	{
		AnswerWithMessage(read, TakeMapTurn(PackWorldPrefabs));
	}

	/// <summary>In the layout of <see cref="MapData.Serialize"/>.</summary>
	private static async Task<byte[]> PackWorldPrefabs()
	{
		var world = await FindWorldPrefabs();
		return await PackAnswer(nameof(RPC_LoadMap), writer => WriteWorldPrefabs(writer, world));
	}

	private static void WriteWorldPrefabs(BinaryWriter writer, WorldPrefabs world)
	{
		var count = world.Prefabs?.Count ?? 0;
		writer.Write(count);
		for (int i = 0; i < count; i++)
		{
			var prefab = world.Prefabs[i];
			WriteText(writer, prefab.category);
			writer.Write(prefab.id);
			WriteText(writer, world.Paths.NameOf(prefab.id));
			WriteVector(writer, prefab.position);
			WriteVector(writer, prefab.rotation);
			WriteVector(writer, prefab.scale);
		}
	}

	/// <summary>The whole answer with the picture of the map and the names on it.</summary>
	public readonly struct MapInfo(byte[] message)
	{
		public bool IsValid() => message != null;
	}

	public struct MapData : IDisposable
	{
		public PooledList<PrefabInfo> prefabs;

		public static MapData Parse(WorldData data)
		{
			MapData mapInfo = default;
			mapInfo.prefabs = Pool.Get<PooledList<PrefabInfo>>();
			for (int i = 0; i < data.prefabs.Count; i++)
			{
				var prefab = data.prefabs[i];
				PrefabInfo info = default;
				info.category = prefab.category;
				info.id = prefab.id;
				info.path = StringPool.Get(prefab.id);
				info.position = prefab.position;
				info.rotation = prefab.rotation;
				info.scale = prefab.scale;
				mapInfo.prefabs.Add(info);
			}

			return mapInfo;
		}

		public void Dispose()
		{
			if (prefabs != null)
			{
				Pool.Free(ref prefabs);
			}
		}

		public void Serialize(BridgeWrite write)
		{
			write.WriteObject(prefabs.Count);
			for (int i = 0; i < prefabs.Count; i++)
			{
				prefabs[i].Serialize(write);
			}
		}

		public struct PrefabInfo
		{
			public string category;
			public uint id;
			public string path;
			public Vector3 position;
			public Vector3 rotation;
			public Vector3 scale;

			public void Serialize(BridgeWrite write)
			{
				write.WriteObject(category);
				write.WriteObject(id);
				write.WriteObject(path);
				write.WriteObject(position);
				write.WriteObject(rotation);
				write.WriteObject(scale);
			}
		}
	}

	public struct MapMonument(MonumentInfo monument)
	{
		private string label = monument.displayPhrase.english ?? GetCustomMarkerName(monument.gameObject);
		private Vector3 GetPosition() => TerrainMeta.Normalize(monument.transform.position);

		public bool HasValidLabel()
		{
			return label.Length > 2;
		}

		internal void Write(BinaryWriter writer)
		{
			var position = GetPosition();
			WriteText(writer, label);
			writer.Write(position.x);
			writer.Write(position.z);
		}

		private static string GetCustomMarkerName(GameObject go)
		{
			foreach (var prefab in World.SpawnedPrefabs)
			{
				if (prefab.Value != null && prefab.Value.Contains(go))
				{
					return prefab.Key;
				}
			}
			return go.name;
		}
	}

	public struct MapEntity(BaseEntity entity, MapEntity.Types type)
	{
		private Vector3 GetPosition() => TerrainMeta.Normalize(entity.transform.position);

		private string GetLabel()
		{
			switch (entity)
			{
				case BasePlayer player:
					return player.displayName;
			}

			return null;
		}

		public enum Types
		{
			ActivePlayers,
			SleepingPlayers
		}

		public void Serialize(BridgeWrite write)
		{
			var position = GetPosition();
			var label = GetLabel();
			write.WriteObject((int)type);
			write.WriteObject(entity.net.ID);
			write.WriteObject(!string.IsNullOrEmpty(label));
			if (!string.IsNullOrEmpty(label))
			{
				write.WriteObject(label);
			}
			write.WriteObject(position.x);
			write.WriteObject(position.z);
		}
	}
}
