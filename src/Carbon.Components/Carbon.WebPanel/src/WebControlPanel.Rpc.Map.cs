using Facepunch;
using ProtoBuf;

namespace Carbon;

public static partial class WebControlPanel
{
	public static MapInfo MAPINFO_CACHE;

	private const int MaxMapEntityTypes = 16;

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapView)]
	private static void RPC_LoadMapInfo(BridgeRead read)
	{
		if (!MAPINFO_CACHE.IsValid())
		{
			return;
		}
		var write = StartRpcResponse();
		MAPINFO_CACHE.Serialize(write);
		SendRpcResponse(read.Connection, write);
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
		var heights = GetTerrainMap(TerrainMapKinds.Height).ContinueWith(x => DecompressBytes(x.GetAwaiter().GetResult()), TaskScheduler.Default);
		AnswerWhenDone(read, heights, (write, heightMap) =>
		{
			write.WriteObject(TerrainMeta.HeightMap.res);
			write.WriteObject((int)World.Size);
			write.WriteObject(TerrainMeta.Position.y);
			write.WriteObject(TerrainMeta.Size.y);
			WriteBlob(write, heightMap);
		});
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapData)]
	private static void RPC_LoadMap(BridgeRead read)
	{
		AnswerWhenDone(read, PackWorldPrefabs(), (write, data) => write.WriteObject(data ?? [0, 0, 0, 0]));
	}

	/// <summary>In the layout of <see cref="MapData.Serialize"/>.</summary>
	private static Task<byte[]> PackWorldPrefabs()
	{
		var map = MapData.Parse(World.Serialization.world);
		return Task.Run(() =>
		{
			using (map)
			{
				using var output = new MemoryStream(map.prefabs.Count * 128);
				using var writer = new BinaryWriter(output);
				writer.Write(map.prefabs.Count);
				foreach (var prefab in map.prefabs)
				{
					WriteText(writer, prefab.category);
					writer.Write(prefab.id);
					WriteText(writer, prefab.path);
					WriteVector(writer, prefab.position);
					WriteVector(writer, prefab.rotation);
					WriteVector(writer, prefab.scale);
				}
				return output.ToArray();
			}
		});
	}

	public struct MapInfo
	{
		private int imageWidth;
		private int imageHeight;
		private byte[] imageData;
		private uint worldSize;

		public bool IsValid() => imageData != null;

		public static MapInfo Get(float scale)
		{
			scale = scale.Clamp(.1f, 1f);

			MapInfo info = default;
			info.imageData = MapImageRenderer.Render(out var width, out var height, out _, scale: scale, lossy: false, transparent: true, oceanMargin: 0);
			info.imageWidth = width;
			info.imageHeight = height;
			info.worldSize = World.Size;
			Logger.Warn($"Processed WebControlPanel map");
			return info;
		}

		public void Serialize(BridgeWrite write)
		{
			write.WriteObject(imageWidth);
			write.WriteObject(imageHeight);
			write.WriteObject(imageData.Length);
			write.WriteObject(imageData);
			write.WriteObject(worldSize);

			using var monuments = Pool.Get<PooledList<MapMonument>>();
			for (int i = 0; i < TerrainMeta.Path.Monuments.Count; i++)
			{
				var info = new MapMonument(TerrainMeta.Path.Monuments[i]);
				if (!info.HasValidLabel())
				{
					continue;
				}
				monuments.Add(info);
			}
			write.WriteObject(monuments.Count);
			for (int i = 0; i < monuments.Count; i++)
			{
				monuments[i].Serialize(write);
			}
		}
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

		public void Serialize(BridgeWrite write)
		{
			var position = GetPosition();
			write.WriteObject(label);
			write.WriteObject(position.x);
			write.WriteObject(position.z);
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
