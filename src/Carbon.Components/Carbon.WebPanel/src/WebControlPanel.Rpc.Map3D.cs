using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using ProtoBuf;
#if FERRITE
using Ferrite.Collections;
#else
using Unity.Collections;
#endif

namespace Carbon;

/// <summary>
/// What the 3D map of the Control Panel shows: the terrain with everything that colors it, the prefabs of the world, trees and bushes,
/// roads and rails, and the time of day. Nothing in here changes the server.
/// The large answers are kept, as the world stays the same after it loaded. They may take their time, but never a noticeable part of a frame:
/// one is collected at a time, a little per frame, and everything that doesn't need the game happens on a thread the game goes before.
/// The other part is app/tools/control-panel/map3d/ in the Carbon.Documentation repository.
/// </summary>
public static partial class WebControlPanel
{
	/// <summary>Goes up when an answer changes its layout, so the panel can tell that it doesn't fit.</summary>
	private const int Map3DVersion = 1;
	private const float MapResourcesLast = 60f;
	private const float MapPathRadiusStep = 2f;
	private const double MapMsPerFrame = 0.5;
	/// <summary>Bytes of a terrain map that get copied in one frame.</summary>
	private const int TerrainPartSize = 1024 * 1024;

	private const int PlantsPerPart = 4096;

	private static readonly WorkQueue mapWork = new("Carbon.WebPanel.Map", 1, int.MaxValue);
	private static readonly SemaphoreSlim mapTurns = new(1);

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

	/// <summary>A terrain map as the answer that gets sent, which ends with its compressed data.</summary>
	private struct CompressedTerrainMap
	{
		public int Resolution;
		public int RawLength;
		public byte[] Message;
		public int DataAt;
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
		AnswerWithMessage(read, GetMessage(GetTerrainMap(kind)));
	}

	private static async Task<byte[]> GetMessage(Task<CompressedTerrainMap> map)
	{
		return (await map).Message;
	}

	/// <summary>The prefabs of the world. There are none on levels made by hand, what is in those comes with their scene.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapData)]
	private static void RPC_MapPrefabs(BridgeRead read)
	{
		if (mapPrefabs is null or { IsFaulted: true })
		{
			mapPrefabs = TakeMapTurn(PackMapPrefabs);
		}
		AnswerWithMessage(read, mapPrefabs);
	}

	/// <summary>Trees and bushes. Those are entities, so they aren't with the prefabs of the world.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapData)]
	private static void RPC_MapResources(BridgeRead read)
	{
		if (mapResources is null or { IsFaulted: true } || mapResources.IsCompleted && Time.realtimeSinceStartup - mapResourcesTime > MapResourcesLast)
		{
			mapResources = TakeMapTurn(PackMapResources);
			mapResourcesTime = Time.realtimeSinceStartup;
		}
		AnswerWithMessage(read, mapResources);
	}

	/// <summary>Roads and rails, with what PathList.CreateMesh bends their meshes by.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapView)]
	private static void RPC_MapPaths(BridgeRead read)
	{
		if (mapPaths is null or { IsFaulted: true })
		{
			mapPaths = TakeMapTurn(PackMapPaths);
		}
		AnswerWithMessage(read, mapPaths);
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

	/// <summary>Starts on the main thread once nothing else of the map is being collected, so that together they stay below what one may take.</summary>
	private static async Task<T> TakeMapTurn<T>(Func<Task<T>> collect)
	{
		await mapTurns.WaitAsync();
		try
		{
			await NextFrame();
			return await collect();
		}
		finally
		{
			mapTurns.Release();
		}
	}

	private static Task<CompressedTerrainMap> GetTerrainMap(TerrainMapKinds kind)
	{
		if (terrainMaps.TryGetValue(kind, out var known) && !known.IsFaulted)
		{
			return known;
		}

		return terrainMaps[kind] = TakeMapTurn(() => kind switch
		{
			TerrainMapKinds.Height => PackTerrainMap(kind, TerrainMeta.HeightMap),
			TerrainMapKinds.Splat => PackTerrainMap(kind, TerrainMeta.SplatMap),
			TerrainMapKinds.Biome => PackTerrainMap(kind, TerrainMeta.BiomeMap),
			TerrainMapKinds.Topology => PackTerrainMap(kind, TerrainMeta.TopologyMap),
			TerrainMapKinds.Water => PackTerrainMap(kind, TerrainMeta.WaterMap),
			TerrainMapKinds.Alpha => PackTerrainMap(kind, TerrainMeta.AlphaMap),
			_ => throw new ArgumentOutOfRangeException(nameof(kind))
		});
	}

	/// <summary>The maps are in native memory that goes away with the world, so only the main thread reads them.</summary>
	private static async Task<CompressedTerrainMap> PackTerrainMap<T>(TerrainMapKinds kind, TerrainMap<T> map) where T : unmanaged
	{
		var hasMap = map != null && map.res > 0 && map.src.IsCreated;
		var resolution = hasMap ? map.res : 0;
		var bytesPerElement = hasMap ? map.BytesPerElement() : 0;
		var length = hasMap ? map.src.Length * bytesPerElement : 0;

		using var output = new PartStream();
		using var writer = new BinaryWriter(output);
		WriteAnswerStart(writer, Vault.Pool.Get(nameof(RPC_MapTerrainData)));
		writer.Write((int)kind);
		writer.Write(resolution);
		writer.Write(hasMap ? length / bytesPerElement / (resolution * resolution) : 0);
		writer.Write(bytesPerElement);
		writer.Write(length);
		var lengthAt = SkipLength(writer);
		if (hasMap)
		{
			var part = System.Buffers.ArrayPool<byte>.Shared.Rent(TerrainPartSize);
			var gzip = new GZipStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true);
			for (int at = 0; at < length; at += TerrainPartSize)
			{
				if (map == null || !map.src.IsCreated)
				{
					throw new InvalidOperationException("The world went away while its terrain was being read");
				}
				var count = Math.Min(TerrainPartSize, length - at);
				NativeArray<byte>.Copy(map.src.Reinterpret<byte>(bytesPerElement), at, part, 0, count);
				await mapWork.Run(() =>
				{
					gzip.Write(part, 0, count);
					return true;
				});
				await NextFrame();
			}
			await mapWork.Run(() =>
			{
				gzip.Dispose();
				return true;
			});
			System.Buffers.ArrayPool<byte>.Shared.Return(part);
		}
		return new CompressedTerrainMap
		{
			Resolution = resolution,
			RawLength = length,
			Message = await mapWork.Run(() => FinishWithLength(output, lengthAt)),
			DataAt = lengthAt + sizeof(int)
		};
	}

	/// <summary>Leaves room for the length of what follows until the end, which <see cref="FinishWithLength"/> fills in.</summary>
	private static int SkipLength(BinaryWriter writer)
	{
		writer.Flush();
		var at = (int)writer.BaseStream.Length;
		writer.Write(0);
		writer.Flush();
		return at;
	}

	private static byte[] FinishWithLength(PartStream output, int lengthAt)
	{
		var message = output.ToArray();
		BitConverter.GetBytes(message.Length - lengthAt - sizeof(int)).CopyTo(message, lengthAt);
		return message;
	}

	private static async Task<byte[]> PackMapPrefabs()
	{
		var world = await FindWorldPrefabs();
		return await PackMapData(nameof(RPC_MapPrefabs), writer =>
		{
			var count = world.Prefabs?.Count ?? 0;
			world.Paths.Write(writer);
			writer.Write(count);
			for (int i = 0; i < count; i++)
			{
				var prefab = world.Prefabs[i];
				writer.Write(world.Paths.IndexOf(prefab.id));
				WriteText(writer, prefab.category);
				WriteVector(writer, prefab.position);
				WriteVector(writer, prefab.rotation);
				WriteVector(writer, prefab.scale);
			}
		});
	}

	/// <summary>What the map file has. Nothing changes that after the world loaded, so any thread can read it. The names of the prefabs are the game's.</summary>
	private static async Task<WorldPrefabs> FindWorldPrefabs()
	{
		var prefabs = World.Serialization?.world?.prefabs;
		var paths = new MapPrefabPaths();
		if (prefabs != null)
		{
			await mapWork.Run(() =>
			{
				for (int i = 0; i < prefabs.Count; i++)
				{
					paths.IndexOf(prefabs[i].id);
				}
				return true;
			});
			await NextFrame();
			paths.FindNames();
		}
		return new WorldPrefabs { Prefabs = prefabs, Paths = paths };
	}

	/// <summary>There can be a hundred thousand among several times as many entities.</summary>
	private static async Task<byte[]> PackMapResources()
	{
		var paths = new MapPrefabPaths();
		// In parts from the pool, because this is done again and again and the garbage collector stops the whole server.
		var parts = new List<MapPlant[]>();
		var count = 0;
		var entities = BaseNetworkable.serverEntities.entityList.Values;
		var budget = new FrameBudget(MapMsPerFrame);
		// Backwards, because an entity that goes away between two frames gets replaced by the last one. That one was looked at already.
		for (int i = entities.Count - 1; i >= 0; i--)
		{
			if (budget.IsSpent)
			{
				await NextFrame();
				budget.Restart();
				i = Math.Min(i, entities.Count - 1);
				if (i < 0)
				{
					break;
				}
			}
			if (entities[i] is not (TreeEntity or BushEntity) || entities[i] is not { IsDestroyed: false } plant)
			{
				continue;
			}
			if (count % PlantsPerPart == 0)
			{
				parts.Add(System.Buffers.ArrayPool<MapPlant>.Shared.Rent(PlantsPerPart));
			}
			var transform = plant.transform;
			parts[^1][count++ % PlantsPerPart] = new()
			{
				Path = paths.IndexOf(plant.prefabID),
				Position = transform.position,
				Rotation = transform.rotation,
				Scale = transform.localScale
			};
		}
		paths.FindNames();

		return await PackMapData(nameof(RPC_MapResources), writer =>
		{
			paths.Write(writer);
			writer.Write(count);
			var bytes = System.Buffers.ArrayPool<byte>.Shared.Rent(PlantsPerPart * MapPlant.Size);
			for (int i = 0; i < parts.Count; i++)
			{
				var plants = parts[i].AsSpan(0, Math.Min(PlantsPerPart, count - i * PlantsPerPart));
				MemoryMarshal.AsBytes(plants).CopyTo(bytes);
				writer.Write(bytes, 0, plants.Length * MapPlant.Size);
				System.Buffers.ArrayPool<MapPlant>.Shared.Return(parts[i]);
			}
			System.Buffers.ArrayPool<byte>.Shared.Return(bytes);
		});
	}

	private static async Task<byte[]> PackMapPaths()
	{
		var entries = new List<MapPathInfo>();
		if (TerrainMeta.Path != null)
		{
			await AddMapPaths(entries, TerrainMeta.Path.Roads, 0);
			await AddMapPaths(entries, TerrainMeta.Path.Rails, 1);
		}

		return await PackMapData(nameof(RPC_MapPaths), writer =>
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

	private static async Task AddMapPaths(List<MapPathInfo> entries, List<PathList> lists, int kind)
	{
		if (lists == null)
		{
			return;
		}
		var budget = new FrameBudget(MapMsPerFrame);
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
				if (budget.IsSpent)
				{
					await NextFrame();
					budget.Restart();
				}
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

	/// <summary>An answer that is only compressed data. Written on another thread, so nothing in there may touch the game.</summary>
	private static Task<byte[]> PackMapData(string rpc, Action<BinaryWriter> writeData)
	{
		var id = Vault.Pool.Get(rpc);
		return mapWork.Run(() =>
		{
			using var output = new PartStream();
			using var start = new BinaryWriter(output);
			WriteAnswerStart(start, id);
			var lengthAt = SkipLength(start);
			var gzip = new GZipStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true);
			using (var writer = new BinaryWriter(new BufferedStream(gzip, 64 * 1024)))
			{
				writeData(writer);
			}
			return FinishWithLength(output, lengthAt);
		});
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

	/// <summary>A tree or bush, in memory exactly like it gets sent.</summary>
	[StructLayout(LayoutKind.Sequential, Pack = 4)]
	private struct MapPlant
	{
		public const int Size = 44;

		public int Path;
		public Vector3 Position;
		public Quaternion Rotation;
		public Vector3 Scale;
	}

	private struct WorldPrefabs
	{
		/// <summary>Null on levels made by hand.</summary>
		public List<PrefabData> Prefabs;
		public MapPrefabPaths Paths;
	}

	/// <summary>Every path once, in front of the prefabs that point to them.</summary>
	private sealed class MapPrefabPaths
	{
		private readonly List<uint> _ids = [];
		private readonly Dictionary<uint, int> _indexes = [];
		private string[] _names = [];

		public int IndexOf(uint prefabId)
		{
			if (!_indexes.TryGetValue(prefabId, out var index))
			{
				_indexes[prefabId] = index = _ids.Count;
				_ids.Add(prefabId);
			}
			return index;
		}

		/// <summary>Needs the main thread, unlike the rest. Done once all prefabs are known.</summary>
		public void FindNames()
		{
			_names = [.. _ids.Select(StringPool.Get)];
		}

		public string NameOf(uint prefabId)
		{
			return _names[_indexes[prefabId]];
		}

		public void Write(BinaryWriter writer)
		{
			writer.Write(_names.Length);
			foreach (var name in _names)
			{
				WriteText(writer, name);
			}
		}
	}
}
