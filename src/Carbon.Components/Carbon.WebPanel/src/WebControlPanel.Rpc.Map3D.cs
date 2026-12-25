using System.IO.Compression;
using System.Text;

namespace Carbon;

/// <summary>
/// What the 3D map of the Control Panel shows: the terrain with everything that colors it, the prefabs of the world, trees and bushes,
/// roads and rails, and the time of day. Nothing in here changes the server.
/// The large answers get compressed on another thread and are kept, as the world stays the same after it loaded.
/// The other part is app/tools/control-panel/map3d/ in the Carbon.Documentation repository.
/// </summary>
public static partial class WebControlPanel
{
	/// <summary>Goes up when an answer changes its layout, so the panel can tell that it doesn't fit.</summary>
	private const int Map3DVersion = 1;
	private const float MapResourcesLast = 60f;
	private const float MapPathRadiusStep = 2f;
	/// <summary>Of the frames that collect the trees.</summary>
	private const double MapResourcesMsPerFrame = 2;

	private static readonly Dictionary<TerrainMapKinds, Task<CompressedTerrainMap>> terrainMaps = [];
	private static Task<byte[]> mapPrefabs;
	private static Task<byte[]> mapResources;
	private static Task<byte[]> mapPaths;
	private static float mapResourcesTime;

	/// <summary>The panel sends these numbers. Only add at the end.</summary>
	private enum TerrainMapKinds
	{
		Height,
		Splat,
		Biome,
		Topology,
		Water,
		Alpha
	}

	private struct CompressedTerrainMap
	{
		public int Resolution;
		public int Channels;
		public int BytesPerElement;
		public int RawLength;
		public byte[] Data;
	}

	private struct MapPathInfo
	{
		public string Name;
		public int Kind;
		public int Hierarchy;
		public float Width;
		public float RandomScale;
		public float MeshOffset;
		public float TerrainOffset;
		public byte Flags;
		public int MinIndex;
		public int MaxIndex;
		public float Length;
		public Vector3[] Points;
		public Vector3[] Tangents;
		public float[] Radii;
	}

	/// <summary>What the panel needs before the large parts: which world it is, the sizes of its maps, how the ground is colored, monuments and the time.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapView)]
	private static void RPC_MapWorldInfo(BridgeRead read)
	{
		var write = StartRpcResponse();
		write.WriteObject(Map3DVersion);

		write.WriteObject(World.Name ?? string.Empty);
		write.WriteObject(ConVar.Server.level ?? string.Empty);
		write.WriteObject(World.Procedural);
		write.WriteObject(!string.IsNullOrEmpty(World.Url));
		write.WriteObject(World.Size);
		write.WriteObject(World.Seed);

		write.WriteObject(TerrainMeta.Position);
		write.WriteObject(TerrainMeta.Size);
		write.WriteObject(WaterSystem.OceanLevel);

		WriteResolution(write, TerrainMeta.HeightMap);
		WriteResolution(write, TerrainMeta.SplatMap);
		WriteResolution(write, TerrainMeta.BiomeMap);
		WriteResolution(write, TerrainMeta.TopologyMap);
		WriteResolution(write, TerrainMeta.WaterMap);
		WriteResolution(write, TerrainMeta.AlphaMap);

		WriteTerrainConfig(write, TerrainMeta.Config);

		var monuments = TerrainMeta.Path != null ? TerrainMeta.Path.Monuments : null;
		var monumentCount = monuments?.Count ?? 0;
		write.WriteObject(monumentCount);
		for (int i = 0; i < monumentCount; i++)
		{
			var monument = monuments[i];
			var label = monument.displayPhrase?.english;
			write.WriteObject(string.IsNullOrEmpty(label) ? monument.name : label);
			write.WriteObject(monument.PrefabID != 0 ? StringPool.Get(monument.PrefabID) ?? string.Empty : string.Empty);
			write.WriteObject(monument.transform.position);
			WriteRotation(write, monument.transform.rotation);
		}

		WriteMapTime(write);
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>One map of the terrain. Its channels come one after another, each row by row, as TerrainMap has them.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapTerrain)]
	private static void RPC_MapTerrainData(BridgeRead read)
	{
		var kind = (TerrainMapKinds)read.Int32();
		if (!Enum.IsDefined(typeof(TerrainMapKinds), kind))
		{
			return;
		}
		AnswerWhenDone(read, GetTerrainMap(kind), (write, map) =>
		{
			write.WriteObject((int)kind);
			write.WriteObject(map.Resolution);
			write.WriteObject(map.Channels);
			write.WriteObject(map.BytesPerElement);
			write.WriteObject(map.RawLength);
			WriteBlob(write, map.Data);
		});
	}

	/// <summary>The prefabs of the world. There are none on levels made by hand, what is in those comes with their scene.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapData)]
	private static void RPC_MapPrefabs(BridgeRead read)
	{
		if (mapPrefabs is null or { IsFaulted: true })
		{
			mapPrefabs = PackMapPrefabs();
		}
		AnswerWhenDone(read, mapPrefabs, WriteBlob);
	}

	/// <summary>Trees and bushes. Those are entities, so they aren't with the prefabs of the world.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapData)]
	private static void RPC_MapResources(BridgeRead read)
	{
		if (mapResources is null or { IsFaulted: true } || mapResources.IsCompleted && Time.realtimeSinceStartup - mapResourcesTime > MapResourcesLast)
		{
			mapResources = PackMapResources();
			mapResourcesTime = Time.realtimeSinceStartup;
		}
		AnswerWhenDone(read, mapResources, WriteBlob);
	}

	/// <summary>Roads and rails, with what PathList.CreateMesh bends their meshes by.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapView)]
	private static void RPC_MapPaths(BridgeRead read)
	{
		if (mapPaths is null or { IsFaulted: true })
		{
			mapPaths = PackMapPaths();
		}
		AnswerWhenDone(read, mapPaths, WriteBlob);
	}

	/// <summary>Time of day, and where the sun and the moon are. The panel asks for it again and again.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapView)]
	private static void RPC_MapTime(BridgeRead read)
	{
		var write = StartRpcResponse();
		WriteMapTime(write);
		SendRpcResponse(read.Connection, write);
	}

	private static Task<CompressedTerrainMap> GetTerrainMap(TerrainMapKinds kind)
	{
		if (terrainMaps.TryGetValue(kind, out var known) && !known.IsFaulted)
		{
			return known;
		}

		// Copied here on the main thread, as the maps are in native memory.
		var raw = CopyTerrainMap(kind switch
		{
			TerrainMapKinds.Height => TerrainMeta.HeightMap,
			TerrainMapKinds.Splat => TerrainMeta.SplatMap,
			TerrainMapKinds.Biome => TerrainMeta.BiomeMap,
			TerrainMapKinds.Topology => TerrainMeta.TopologyMap,
			TerrainMapKinds.Water => TerrainMeta.WaterMap,
			TerrainMapKinds.Alpha => TerrainMeta.AlphaMap,
			_ => (TerrainMap)null
		}, out var resolution, out var bytesPerElement);

		return terrainMaps[kind] = raw == null || resolution == 0
			? Task.FromResult<CompressedTerrainMap>(default)
			: Task.Run(() => new CompressedTerrainMap
			{
				Resolution = resolution,
				Channels = raw.Length / bytesPerElement / (resolution * resolution),
				BytesPerElement = bytesPerElement,
				RawLength = raw.Length,
				Data = CompressBytes(raw)
			});
	}

	private static byte[] CopyTerrainMap(TerrainMap map, out int resolution, out int bytesPerElement)
	{
		resolution = map != null ? map.res : 0;
		switch (map)
		{
			case TerrainMap<short> shorts:
				bytesPerElement = sizeof(short);
				return shorts.ToByteArray();
			case TerrainMap<byte> bytes:
				bytesPerElement = sizeof(byte);
				return bytes.ToByteArray();
			case TerrainMap<int> ints:
				bytesPerElement = sizeof(int);
				return ints.ToByteArray();
			default:
				bytesPerElement = 0;
				return null;
		}
	}

	private static Task<byte[]> PackMapPrefabs()
	{
		var paths = new MapPrefabPaths();
		var entries = new List<(int path, string category, Vector3 position, Vector3 rotation, Vector3 scale)>();
		if (World.Serialization?.world?.prefabs is { } prefabs)
		{
			for (int i = 0; i < prefabs.Count; i++)
			{
				var prefab = prefabs[i];
				entries.Add((paths.IndexOf(prefab.id), prefab.category, prefab.position, prefab.rotation, prefab.scale));
			}
		}

		return PackMapData(writer =>
		{
			paths.Write(writer);
			writer.Write(entries.Count);
			foreach (var (path, category, position, rotation, scale) in entries)
			{
				writer.Write(path);
				WriteText(writer, category);
				WriteVector(writer, position);
				WriteVector(writer, rotation);
				WriteVector(writer, scale);
			}
		});
	}

	/// <summary>There can be a hundred thousand, so it collects them over several frames.</summary>
	private static async Task<byte[]> PackMapResources()
	{
		var plants = new List<BaseNetworkable>();
		var values = BaseNetworkable.serverEntities.entityList.Values;
		for (int i = 0; i < values.Count; i++)
		{
			if (values[i] is TreeEntity or BushEntity)
			{
				plants.Add(values[i]);
			}
		}

		var paths = new MapPrefabPaths();
		var entries = new List<(int path, Vector3 position, Quaternion rotation, Vector3 scale)>(plants.Count);
		var budget = new FrameBudget(MapResourcesMsPerFrame);
		foreach (var plant in plants)
		{
			if (budget.IsSpent)
			{
				await NextFrame();
				budget.Restart();
			}
			if (plant == null || plant.IsDestroyed)
			{
				continue;
			}
			var transform = plant.transform;
			entries.Add((paths.IndexOf(plant.prefabID), transform.position, transform.rotation, transform.localScale));
		}

		return await PackMapData(writer =>
		{
			paths.Write(writer);
			writer.Write(entries.Count);
			foreach (var (path, position, rotation, scale) in entries)
			{
				writer.Write(path);
				WriteVector(writer, position);
				writer.Write(rotation.x);
				writer.Write(rotation.y);
				writer.Write(rotation.z);
				writer.Write(rotation.w);
				WriteVector(writer, scale);
			}
		});
	}

	private static Task<byte[]> PackMapPaths()
	{
		var entries = new List<MapPathInfo>();
		if (TerrainMeta.Path != null)
		{
			AddMapPaths(entries, TerrainMeta.Path.Roads, 0);
			AddMapPaths(entries, TerrainMeta.Path.Rails, 1);
		}

		return PackMapData(writer =>
		{
			writer.Write(entries.Count);
			foreach (var entry in entries)
			{
				WriteText(writer, entry.Name);
				writer.Write(entry.Kind);
				writer.Write(entry.Hierarchy);
				writer.Write(entry.Width);
				writer.Write(entry.RandomScale);
				writer.Write(entry.MeshOffset);
				writer.Write(entry.TerrainOffset);
				writer.Write(entry.Flags);
				writer.Write(entry.MinIndex);
				writer.Write(entry.MaxIndex);
				writer.Write(entry.Length);
				writer.Write(entry.Points.Length);
				foreach (var point in entry.Points)
				{
					WriteVector(writer, point);
				}
				foreach (var tangent in entry.Tangents)
				{
					WriteVector(writer, tangent);
				}
				writer.Write(MapPathRadiusStep);
				writer.Write(entry.Radii.Length);
				foreach (var radius in entry.Radii)
				{
					writer.Write(radius);
				}
			}
		});
	}

	private static void AddMapPaths(List<MapPathInfo> entries, List<PathList> lists, int kind)
	{
		if (lists == null)
		{
			return;
		}
		foreach (var list in lists)
		{
			if (list?.Path is not { Points.Length: >= 2 } path)
			{
				continue;
			}
			var length = path.Length;
			// The noise in the width is native code, so the panel can't work it out by itself.
			var radii = new float[Mathf.Max(2, Mathf.CeilToInt(length / MapPathRadiusStep) + 1)];
			for (int i = 0; i < radii.Length; i++)
			{
				radii[i] = PathList.GetRadius(Mathf.Min(i * MapPathRadiusStep, length), length, list.Width * 0.5f, list.RandomScale, false);
			}
			entries.Add(new()
			{
				Name = list.Name,
				Kind = kind,
				Hierarchy = list.Hierarchy,
				Width = list.Width,
				RandomScale = list.RandomScale,
				MeshOffset = list.MeshOffset,
				TerrainOffset = list.TerrainOffset,
				Flags = (byte)((list.Spline ? 1 : 0) | (path.Circular ? 2 : 0) | (list.Start ? 4 : 0) | (list.End ? 8 : 0)),
				MinIndex = path.MinIndex,
				MaxIndex = path.MaxIndex,
				Length = length,
				Points = [.. path.Points],
				Tangents = path.Tangents?.Length == path.Points.Length ? [.. path.Tangents] : new Vector3[path.Points.Length],
				Radii = radii
			});
		}
	}

	/// <summary>Writes and compresses on another thread, so nothing in there may touch the game.</summary>
	private static Task<byte[]> PackMapData(Action<BinaryWriter> writeData)
	{
		return Task.Run(() =>
		{
			using var output = new MemoryStream();
			using (var writer = new BinaryWriter(new BufferedStream(new GZipStream(output, System.IO.Compression.CompressionLevel.Fastest), 64 * 1024)))
			{
				writeData(writer);
			}
			return output.ToArray();
		});
	}

	private static byte[] CompressBytes(byte[] data)
	{
		using var output = new MemoryStream();
		using (var gzip = new GZipStream(output, System.IO.Compression.CompressionLevel.Fastest))
		{
			gzip.Write(data, 0, data.Length);
		}
		return output.ToArray();
	}

	private static byte[] DecompressBytes(CompressedTerrainMap map)
	{
		var data = new byte[map.RawLength];
		using var gzip = new GZipStream(new MemoryStream(map.Data ?? []), CompressionMode.Decompress);
		using var output = new MemoryStream(data);
		gzip.CopyTo(output);
		return data;
	}

	private static void WriteBlob(BridgeWrite write, byte[] data)
	{
		write.WriteObject(data?.Length ?? 0);
		if (data != null)
		{
			write.WriteObject(data);
		}
	}

	private static void WriteMapTime(BridgeWrite write)
	{
		var sky = TOD_Sky.Instance;
		write.WriteObject(sky != null);
		if (sky == null)
		{
			return;
		}
		write.WriteObject(sky.Cycle.Hour);
		write.WriteObject(sky.Cycle.Day);
		write.WriteObject(sky.Cycle.Month);
		write.WriteObject(sky.Cycle.Year);
		write.WriteObject(sky.IsDay);
		write.WriteObject(sky.SunDirection);
		write.WriteObject(sky.MoonDirection);
	}

	private static void WriteResolution(BridgeWrite write, TerrainMap map)
	{
		write.WriteObject(map != null ? map.res : 0);
	}

	private static void WriteTerrainConfig(BridgeWrite write, TerrainConfig config)
	{
		write.WriteObject(config != null);
		if (config == null)
		{
			return;
		}
		write.WriteObject(config.TextureArrayBundle ?? string.Empty);
		WriteTexturePaths(write, config.AlbedoArrays);
		WriteTexturePaths(write, config.NormalArrays);

		var splats = config.Splats ?? [];
		write.WriteObject(splats.Length);
		foreach (var splat in splats)
		{
			write.WriteObject(splat.Name ?? string.Empty);
			WriteBiomeSplat(write, splat.AridColor, splat.AridOverlay);
			WriteBiomeSplat(write, splat.TemperateColor, splat.TemperateOverlay);
			WriteBiomeSplat(write, splat.TundraColor, splat.TundraOverlay);
			WriteBiomeSplat(write, splat.ArcticColor, splat.ArcticOverlay);
			WriteBiomeSplat(write, splat.JungleColor, splat.JungleOverlay);
			write.WriteObject(splat.SplatTiling);
			write.WriteObject(splat.UVMIXMult);
			write.WriteObject(splat.UVMIXStart);
			write.WriteObject(splat.UVMIXDist);
		}
	}

	private static void WriteTexturePaths(BridgeWrite write, DynamicResourceRef<Texture>[] textures)
	{
		var count = textures?.Length ?? 0;
		write.WriteObject(count);
		for (int i = 0; i < count; i++)
		{
			write.WriteObject(textures[i]?.Path ?? string.Empty);
		}
	}

	private static void WriteBiomeSplat(BridgeWrite write, Color color, TerrainConfig.SplatOverlay overlay)
	{
		overlay ??= new();
		WriteColor(write, color);
		WriteColor(write, overlay.Color);
		write.WriteObject(overlay.Smoothness);
		write.WriteObject(overlay.NormalIntensity);
		write.WriteObject(overlay.BlendFactor);
		write.WriteObject(overlay.BlendFalloff);
	}

	private static void WriteColor(BridgeWrite write, Color color)
	{
		write.WriteObject(color.r);
		write.WriteObject(color.g);
		write.WriteObject(color.b);
		write.WriteObject(color.a);
	}

	private static void WriteRotation(BridgeWrite write, Quaternion rotation)
	{
		write.WriteObject(rotation.x);
		write.WriteObject(rotation.y);
		write.WriteObject(rotation.z);
		write.WriteObject(rotation.w);
	}

	private static void WriteVector(BinaryWriter writer, Vector3 value)
	{
		writer.Write(value.x);
		writer.Write(value.y);
		writer.Write(value.z);
	}

	private static void WriteText(BinaryWriter writer, string value)
	{
		var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
		writer.Write(bytes.Length);
		writer.Write(bytes);
	}

	/// <summary>Every path once, in front of the prefabs that point to them.</summary>
	private sealed class MapPrefabPaths
	{
		private readonly List<string> _paths = [];
		private readonly Dictionary<uint, int> _indexes = [];

		public int IndexOf(uint prefabId)
		{
			if (!_indexes.TryGetValue(prefabId, out var index))
			{
				_indexes[prefabId] = index = _paths.Count;
				_paths.Add(StringPool.Get(prefabId));
			}
			return index;
		}

		public void Write(BinaryWriter writer)
		{
			writer.Write(_paths.Count);
			foreach (var path in _paths)
			{
				WriteText(writer, path);
			}
		}
	}
}
