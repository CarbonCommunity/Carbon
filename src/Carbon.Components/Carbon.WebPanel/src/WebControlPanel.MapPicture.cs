#if FERRITE
using Ferrite.Collections;
using Ferrite.Collections.LowLevel.Unsafe;
using Ferrite.Experimental.Rendering;
#else
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine.Experimental.Rendering;
#endif

namespace Carbon;

/// <summary>
/// The picture of the 2D map. It looks like the one of <see cref="MapImageRenderer"/>, but that one stops the server for seconds.
/// This is drawn by a few threads that the game goes before, in native memory so that the garbage collector has nothing to do with it.
/// </summary>
public static partial class WebControlPanel
{
	private const int PictureRowsPerPart = 32;

	private static readonly WorkQueue pictureWork = new("Carbon.WebPanel.Picture", Math.Min(4, Math.Max(1, Environment.ProcessorCount / 4)), int.MaxValue);
	/// <summary>The answer with the picture, once it's drawn. Null as long as nothing needed it.</summary>
	private static Task<byte[]> mapPicture;
	private static Task pictureParts;
	private static volatile bool isWorldGoing;

	private static void StartMapPicture()
	{
		if (mapPicture == null || mapPicture.IsCompleted && !MAPINFO_CACHE.IsValid())
		{
			mapPicture = DrawMapPicture(config.Panel.MapImageScale.Clamp(.1f, 1f));
		}
	}

	/// <summary>The threads read the terrain, which goes away right after this.</summary>
	private static void StopMapPicture()
	{
		isWorldGoing = true;
		try
		{
			pictureParts?.Wait(TimeSpan.FromSeconds(5));
		}
		catch (AggregateException)
		{
			// Whoever waits for the picture logs it.
		}
	}

	private static async Task<byte[]> DrawMapPicture(float scale)
	{
		var size = (int)(World.Size * scale);
		if (size <= 0 || TerrainTexturing.Instance == null || TerrainMeta.HeightMap == null || TerrainMeta.SplatMap == null || TerrainMeta.TopologyMap == null)
		{
			return null;
		}

		var started = System.Diagnostics.Stopwatch.StartNew();
		var worldSize = World.Size;
		var rpc = Vault.Pool.Get(nameof(RPC_LoadMapInfo));
		var painter = new MapPainter(size);
		var pixels = new NativeArray<Color32>(size * size, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
		byte[] message;
		try
		{
			var parts = new List<Task>();
			for (int row = 0; row < size; row += PictureRowsPerPart)
			{
				var from = row;
				parts.Add(pictureWork.Run(() =>
				{
					for (int y = from; y < Math.Min(from + PictureRowsPerPart, size) && !isWorldGoing; y++)
					{
						painter.PaintRow(pixels, y);
					}
					return true;
				}));
			}
			pictureParts = Task.WhenAll(parts);
			await pictureParts;
			if (isWorldGoing)
			{
				return null;
			}

			var monuments = await TakeMapTurn(PackMapMonuments);
			message = await pictureWork.Run(() =>
			{
				using var image = ImageConversion.EncodeNativeArrayToPNG(pixels, GraphicsFormat.R8G8B8A8_SRGB, (uint)size, (uint)size);
				const int start = 5 * sizeof(int);
				var data = new byte[start + image.Length + sizeof(uint) + monuments.Length];
				using var writer = new BinaryWriter(new MemoryStream(data));
				WriteAnswerStart(writer, rpc);
				writer.Write(size);
				writer.Write(size);
				writer.Write(image.Length);
				NativeArray<byte>.Copy(image, 0, data, start, image.Length);
				writer.Seek(image.Length, SeekOrigin.Current);
				writer.Write(worldSize);
				writer.Write(monuments);
				return data;
			});
		}
		catch (Exception ex)
		{
			Logger.Error("Failed to draw the map of the Control Panel", ex);
			return null;
		}
		finally
		{
			pixels.Dispose();
		}

		await NextFrame();
		MAPINFO_CACHE = new MapInfo(message);
		Logger.Log($"Drew the map of the Control Panel in {started.Elapsed.TotalSeconds:0.0}s");
		return message;
	}

	/// <summary>The names on the map and where they are.</summary>
	private static async Task<byte[]> PackMapMonuments()
	{
		var monuments = TerrainMeta.Path != null ? TerrainMeta.Path.Monuments : [];
		using var output = new MemoryStream();
		using var writer = new BinaryWriter(output);
		var count = 0;
		writer.Write(count);
		var budget = new FrameBudget(MapMsPerFrame);
		for (int i = 0; i < monuments.Count; i++)
		{
			if (budget.IsSpent)
			{
				await NextFrame();
				budget.Restart();
			}
			var monument = new MapMonument(monuments[i]);
			if (monument.HasValidLabel())
			{
				monument.Write(writer);
				count++;
			}
		}
		writer.Seek(0, SeekOrigin.Begin);
		writer.Write(count);
		return output.ToArray();
	}

	/// <summary>Has to match MapImageRenderer.RenderPixels with a transparent background and no margin. The game calls all of this from several threads too.</summary>
	private sealed class MapPainter(int size)
	{
		private const int OceanTopology = 384;

		private static readonly (int mask, Vector4 color)[] _grounds =
		[
			(128, MapImageRenderer.GravelColor),
			(64, MapImageRenderer.PebbleColor),
			(8, MapImageRenderer.RockColor),
			(1, MapImageRenderer.DirtColor),
			(16, MapImageRenderer.GrassColor),
			(32, MapImageRenderer.ForestColor),
			(4, MapImageRenderer.SandColor),
			(2, MapImageRenderer.SnowColor)
		];

		private readonly TerrainHeightMap _heights = TerrainMeta.HeightMap;
		private readonly TerrainSplatMap _splats = TerrainMeta.SplatMap;
		private readonly TerrainTopologyMap _topology = TerrainMeta.TopologyMap;
		private readonly TerrainTexturing _texturing = TerrainTexturing.Instance;
		private readonly float _perPixel = 1f / size;
		private readonly float _maxDepth = Mathf.Max(Mathf.Abs(TerrainMeta.HeightMap.GetHeight(0f, 0f)), 5f);
		private readonly Vector4 _water = new(MapImageRenderer.WaterColor.x, MapImageRenderer.WaterColor.y, MapImageRenderer.WaterColor.z, 0.5f);

		public unsafe void PaintRow(NativeArray<Color32> pixels, int row)
		{
			var output = (Color32*)pixels.GetUnsafePtr() + (long)row * size;
			for (int i = 0; i < size; i++)
			{
				output[i] = PaintPixel(i * _perPixel, row * _perPixel);
			}
		}

		private Color PaintPixel(float x, float y)
		{
			var height = _heights.GetHeight(x, y);
			var sun = Math.Max(Vector3.Dot(_heights.GetNormal(x, y), MapImageRenderer.SunDirection), 0f);
			var shoreDistance = _texturing.GetMainlandCoarseVectorToShore(x, y).shoreDist;

			var color = MapImageRenderer.StartColor;
			foreach (var (mask, ground) in _grounds)
			{
				color = Vector4.Lerp(color, ground, _splats.GetSplat(x, y, mask) * ground.w);
			}

			var depth = 0f;
			if (shoreDistance > 0f)
			{
				depth = -height;
				if (depth <= 0f || !_topology.HasTopology(x, y, 16f, OceanTopology))
				{
					depth = Mathf.Max(depth, 0.1f * shoreDistance);
				}
			}
			if (depth > 0f)
			{
				color = Vector4.Lerp(color, _water, Mathf.Clamp(0.5f + depth / 5f, 0f, 1f));
				color = Vector4.Lerp(color, Vector4.zero, Mathf.Clamp(depth / _maxDepth, 0f, 1f));
			}
			else
			{
				color += (sun - 0.5f) * MapImageRenderer.SunPower * color;
				color = (color - MapImageRenderer.Half) * MapImageRenderer.Contrast + MapImageRenderer.Half;
			}
			color *= MapImageRenderer.Brightness;
			return new Color(color.x, color.y, color.z, color.w);
		}
	}
}
