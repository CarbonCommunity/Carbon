using Facepunch;
using Facepunch.Math;
using Newtonsoft.Json;
using Layers = Rust.Layers;

namespace Carbon;

/// <summary>
/// Problems on the map that players report with /mapreport, for the Map Editor.
/// The other part is app/tools/map-editor/reports/ in the Carbon.Documentation repository.
/// </summary>
public static partial class WebControlPanel
{
	public static readonly uint MAP_REPORT = Vault.Pool.Get("RPC_MapReport");

	private const int MaxReportLength = 300;
	private const int MaxOpenReports = 500;
	private const int MaxOpenReportsPerPlayer = 25;
	private const int MaxDoneReports = 100;
	private const float MapReportReach = 500f;
	private const float SamePlace = 0.05f;
	private const int MapReportLayers = Layers.Mask.Default | Layers.Mask.Deployed | Layers.Mask.Vehicle_Detailed | Layers.Mask.AI |
		Layers.Mask.Vehicle_World | Layers.Mask.World | Layers.Mask.Harvestable | Layers.Mask.Construction | Layers.Mask.Terrain |
		Layers.Mask.Transparent | Layers.Mask.Clutter | Layers.Mask.Bush | Layers.Mask.Vehicle_Large | Layers.Mask.Tree;

	private static List<MapReport> mapReports = [];

	/// <summary>All reports, oldest first.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapReports)]
	private static void RPC_MapReports(BridgeRead read)
	{
		var write = StartRpcResponse();
		write.WriteObject(mapReports.Count);
		foreach (var report in mapReports)
		{
			report.Serialize(write);
		}
		SendRpcResponse(read.Connection, write);
	}

	/// <summary>Marks a report as done, or opens it again. Everyone who sees the reports gets it.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.MapReports)]
	private static void RPC_FinishMapReport(BridgeRead read)
	{
		var id = read.Int32();
		var isDone = read.Bool();
		var report = mapReports.Find(x => x.Id == id);
		if (report == null || report.IsDone == isDone)
		{
			return;
		}
		report.IsDone = isDone;
		report.DoneBy = isDone ? (read.Connection.Reference as Account)?.Name ?? string.Empty : string.Empty;
		report.DoneTime = isDone ? Epoch.Current : 0;
		SaveMapReports();
		SendMapReport(report);
	}

	/// <summary>Reports where a player stands and what they look at. Returns what to tell them.</summary>
	public static string ReportMap(BasePlayer player, string text)
	{
		text = Regex.Replace(text, @"\s+", " ").Trim();
		if (text.Length == 0)
		{
			return "Look at the problem and write what is wrong: /mapreport The rock floats here";
		}
		if (mapReports.Count(x => !x.IsDone) >= MaxOpenReports || mapReports.Count(x => !x.IsDone && x.SteamId == player.UserIDString) >= MaxOpenReportsPerPlayer)
		{
			return "There are too many open reports. Try again when some are done.";
		}

		var ray = player.eyes.HeadRay();
		var report = new MapReport
		{
			Id = mapReports.Count == 0 ? 1 : mapReports.Max(x => x.Id) + 1,
			Text = text.Length > MaxReportLength ? text.Substring(0, MaxReportLength) : text,
			Name = player.displayName,
			SteamId = player.UserIDString,
			Time = Epoch.Current,
			MapSize = (int)World.Size,
			Grid = MapHelper.PositionToString(ray.origin),
			Eyes = ToArray(ray.origin),
			Direction = ToArray(ray.direction)
		};
		if (Physics.Raycast(ray, out var hit, MapReportReach, MapReportLayers, QueryTriggerInteraction.Ignore))
		{
			report.Point = ToArray(hit.point);
			FindReported(report, hit);
		}

		mapReports.Add(report);
		SaveMapReports();
		SendMapReport(report);
		return report.Prefab.Length == 0 ? $"Reported, in {report.Grid}." : $"Reported: {GetPrefabTitle(report.Prefab)}, in {report.Grid}.";
	}

	/// <summary>Finds the prefab of the map file that was hit, or else the entity.</summary>
	private static void FindReported(MapReport report, RaycastHit hit)
	{
		using var parents = Pool.Get<PooledList<Vector3>>();
		for (var parent = hit.collider.transform; parent != null; parent = parent.parent)
		{
			parents.Add(parent.position);
		}

		var closest = parents.Count;
		if (hit.collider is not TerrainCollider && World.Serialization?.world?.prefabs is { } prefabs)
		{
			for (int i = 0; i < prefabs.Count && closest > 0; i++)
			{
				Vector3 position = prefabs[i].position;
				for (int p = 0; p < closest; p++)
				{
					if ((parents[p] - position).sqrMagnitude > SamePlace * SamePlace)
					{
						continue;
					}
					closest = p;
					report.Prefab = StringPool.Get(prefabs[i].id) ?? string.Empty;
					report.Object = ToArray(position);
					break;
				}
			}
		}
		if (report.Object == null && hit.collider.GetComponentInParent<BaseEntity>() is { } entity)
		{
			report.Prefab = entity.PrefabName ?? string.Empty;
		}
	}

	private static void SendMapReport(MapReport report)
	{
		if (server == null)
		{
			return;
		}
		using var connections = Pool.Get<PooledList<BridgeConnection>>();
		for (int i = 0; i < server.ConnectionsList.Count; i++)
		{
			if (Account.HasPermission(server.ConnectionsList[i], PermissionTypes.MapReports))
			{
				connections.Add(server.ConnectionsList[i]);
			}
		}
		if (connections.Count == 0)
		{
			return;
		}
		var write = StartRpcResponse(MAP_REPORT);
		report.Serialize(write);
		SendRpcResponse(connections, write);
	}

	private static void LoadMapReports()
	{
		var file = Defines.GetMapReportsFile();
		if (!File.Exists(file))
		{
			return;
		}
		try
		{
			mapReports = JsonConvert.DeserializeObject<List<MapReport>>(File.ReadAllText(file)) ?? [];
			mapReports.RemoveAll(x => x is not { Eyes.Length: 3, Direction.Length: 3 });
		}
		catch (Exception ex)
		{
			File.Copy(file, $"{file}.broken", true);
			Logger.Error("Couldn't read the map reports, so they start over. The old ones are in map.reports.json.broken", ex);
		}
	}

	/// <summary>Writes the reports, without the oldest ones that are done.</summary>
	private static void SaveMapReports()
	{
		var old = mapReports.Where(x => x.IsDone).OrderByDescending(x => x.DoneTime).Skip(MaxDoneReports).ToHashSet();
		mapReports.RemoveAll(old.Contains);
		File.WriteAllText(Defines.GetMapReportsFile(), JsonConvert.SerializeObject(mapReports, Formatting.Indented));
	}

	private static string GetPrefabTitle(string path)
	{
		return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Path.GetFileNameWithoutExtension(path).Replace('_', ' ').Replace('.', ' '));
	}

	private static float[] ToArray(Vector3 value)
	{
		return [value.x, value.y, value.z];
	}

	public class MapReport
	{
		public int Id;
		public string Text = string.Empty;
		public string Name = string.Empty;
		public string SteamId = string.Empty;
		/// <summary>In Unix seconds.</summary>
		public int Time;
		public int MapSize;
		/// <summary>Map square, like F12.</summary>
		public string Grid = string.Empty;
		public float[] Eyes;
		public float[] Direction;
		/// <summary>What the player looked at, null in the sky.</summary>
		public float[] Point;
		/// <summary>Path of the prefab the player looked at, empty for the ground.</summary>
		public string Prefab = string.Empty;
		/// <summary>Where the prefab is in the map file, null when it isn't from there.</summary>
		public float[] Object;
		public bool IsDone;
		public string DoneBy = string.Empty;
		/// <summary>In Unix seconds.</summary>
		public int DoneTime;

		internal void Serialize(BridgeWrite write)
		{
			write.WriteObject(Id);
			write.WriteObject(Text ?? string.Empty);
			write.WriteObject(Name ?? string.Empty);
			write.WriteObject(SteamId ?? string.Empty);
			write.WriteObject(Time);
			write.WriteObject(MapSize);
			write.WriteObject(Grid ?? string.Empty);
			write.WriteObject(ToVector(Eyes));
			write.WriteObject(ToVector(Direction));
			WriteMaybe(write, Point);
			write.WriteObject(Prefab ?? string.Empty);
			WriteMaybe(write, Object);
			write.WriteObject(IsDone);
			write.WriteObject(DoneBy ?? string.Empty);
			write.WriteObject(DoneTime);
		}

		private static void WriteMaybe(BridgeWrite write, float[] value)
		{
			write.WriteObject(value is { Length: 3 });
			if (value is { Length: 3 })
			{
				write.WriteObject(ToVector(value));
			}
		}

		private static Vector3 ToVector(float[] value)
		{
			return new Vector3(value[0], value[1], value[2]);
		}
	}
}
