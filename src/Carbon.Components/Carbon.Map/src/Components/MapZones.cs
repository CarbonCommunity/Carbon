using Facepunch;

namespace Carbon.Components;

/// <summary>
/// The zones of the map. Plugins can ask which ones are at a place, follow players with the hooks <c>OnMapZoneEnter</c> and
/// <c>OnMapZoneLeave</c>, let players off a rule with <c>CanIgnoreMapZone</c>, and add zones of their own.
/// </summary>
public static class MapZones
{
	/// <summary>Meters along a side of the squares the map is divided into, each with a list of the zones that touch it.</summary>
	private const float CellSize = 64f;

	private static readonly List<MapZone> _all = [];
	private static readonly List<MapZone> _none = [];
	private static readonly Dictionary<MapZoneRules, object> _boxedRules = [];
	private static MapZone[] _ofMap = [];
	private static List<MapZone>[] _cells;
	private static int _side;
	private static MapZoneRules _rules;
	private static bool _hasClimate;
	private static MapZoneTracker _tracker;
	private static bool _isSubscribed;

	/// <summary>The same as <see cref="All"/>, but going through it makes no garbage.</summary>
	internal static List<MapZone> List => _all;

	/// <summary>Every zone there is right now.</summary>
	public static IReadOnlyList<MapZone> All => _all;

	/// <summary>The first zone with a name, null if there is none.</summary>
	public static MapZone Find(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return null;
		}

		foreach (var zone in _all)
		{
			if (string.Equals(zone.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				return zone;
			}
		}

		return null;
	}

	/// <summary>Puts a zone on the map. It's gone with the next restart.</summary>
	public static void Add(MapZone zone)
	{
		if (zone is not { IsValid: true })
		{
			throw new ArgumentException("A zone needs a size: a radius, or a top above its bottom and either a size or three corners");
		}

		if (_all.Contains(zone))
		{
			return;
		}

		_all.Add(zone);
		Refresh();
	}

	/// <summary>Takes a zone away. Players in it leave it, and so do its marker and its NPCs.</summary>
	public static bool Remove(MapZone zone)
	{
		if (!_all.Remove(zone))
		{
			return false;
		}

		Refresh();
		return true;
	}

	/// <summary>Call this after changing the place, the size or the rules of a zone.</summary>
	public static void Refresh()
	{
		_rules = MapZoneRules.None;
		_hasClimate = false;

		var hadZones = _tracker != null;

		ClearCells();

		if (_all.Count == 0)
		{
			if (hadZones)
			{
				// Hooks run as players leave, and may add a zone, which needs a tracker and patches of its own.
				var tracker = _tracker;
				_tracker = null;
				MapCore.Current?.UnapplyDelayedPatches();
				tracker.Clear();
				Engine.Object.Destroy(tracker);
			}

			return;
		}

		_side = Mathf.Max(1, Mathf.CeilToInt(World.Size / CellSize));

		if (_cells == null || _cells.Length != _side * _side)
		{
			_cells = new List<MapZone>[_side * _side];
		}

		foreach (var zone in _all)
		{
			zone.Prepare();
			_rules |= zone.Rules;
			_hasClimate |= zone.Radiation > 0f || zone.Comfort > 0f || zone.Temperature != null;

			for (var x = Cell(zone.Area.xMin); x <= Cell(zone.Area.xMax); x++)
			{
				for (var z = Cell(zone.Area.yMin); z <= Cell(zone.Area.yMax); z++)
				{
					(_cells[z * _side + x] ??= Pool.Get<List<MapZone>>()).Add(zone);
				}
			}
		}

		if (!hadZones)
		{
			// Servers without zones don't pay for any of this.
			MapCore.Current?.ApplyDelayedPatches();
			_tracker = Community.Runtime.RuntimeObject.AddComponent<MapZoneTracker>();

			if (!_isSubscribed)
			{
				_isSubscribed = true;
				Community.Runtime.Events.Subscribe(CarbonEvent.CarbonShutdown, _ => Clear());
			}
		}

		_tracker.OnZonesChanged();
	}

	/// <summary>The lists go back to the pool, so nothing may hold on to one while it calls hooks. Those can change zones.</summary>
	private static void ClearCells()
	{
		for (var i = 0; i < (_cells?.Length ?? 0); i++)
		{
			if (_cells[i] != null)
			{
				Pool.FreeUnmanaged(ref _cells[i]);
			}
		}
	}

	/// <summary>Places outside of the map belong to the squares at its edge.</summary>
	private static int Cell(float value) => Mathf.Clamp(Mathf.FloorToInt(value / CellSize + _side / 2f), 0, _side - 1);

	private static List<MapZone> Near(Vector3 position)
	{
		return _cells?[Cell(position.z) * _side + Cell(position.x)] ?? _none;
	}

	/// <summary>One of the zones at a place, null if there is none.</summary>
	public static MapZone GetAt(Vector3 position)
	{
		return FindAt(position, null);
	}

	/// <summary>Adds the zones at a place to a list.</summary>
	public static void GetAt(Vector3 position, List<MapZone> zones)
	{
		foreach (var zone in Near(position))
		{
			if (zone.Contains(position))
			{
				zones.Add(zone);
			}
		}
	}

	/// <summary>A zone at a place that has any of the rules, null if there is none.</summary>
	public static MapZone GetAt(Vector3 position, MapZoneRules rules)
	{
		return FindAt(position, rules);
	}

	private static MapZone FindAt(Vector3 position, MapZoneRules? rules)
	{
		if (rules is { } wanted && (_rules & wanted) == 0)
		{
			return null;
		}

		foreach (var zone in Near(position))
		{
			if ((rules == null || zone.Has(rules.Value)) && zone.Contains(position))
			{
				return zone;
			}
		}

		return null;
	}

	/// <summary>Adds the zones a connected player is in to a list. They're checked twice a second.</summary>
	public static void GetOf(BasePlayer player, List<MapZone> zones)
	{
		if (_tracker != null)
		{
			_tracker.GetOf(player, zones);
		}
	}

	/// <summary>Adds the connected players who are in a zone to a list.</summary>
	public static void GetPlayers(MapZone zone, List<BasePlayer> players)
	{
		if (_tracker != null)
		{
			_tracker.GetPlayers(zone, players);
		}
	}

	/// <summary>Whether a rule of a zone keeps a player from doing something at a place.</summary>
	public static bool IsStopped(BasePlayer player, Vector3 position, MapZoneRules rule)
	{
		if ((_rules & rule) == 0)
		{
			return false;
		}

		using var zones = Pool.Get<PooledList<MapZone>>();

		foreach (var zone in Near(position))
		{
			if (zone.Has(rule) && zone.Contains(position))
			{
				zones.Add(zone);
			}
		}

		foreach (var zone in zones)
		{
			// CanIgnoreMapZone
			if (player == null || HookCaller.CallStaticHook(1779756617, player, zone, Box(rule)) == null)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Hooks take objects, and there are only a few rules.</summary>
	private static object Box(MapZoneRules rule)
	{
		if (!_boxedRules.TryGetValue(rule, out var boxed))
		{
			_boxedRules[rule] = boxed = rule;
		}

		return boxed;
	}

	internal static float GetRadiation(BasePlayer player)
	{
		var amount = 0f;

		if (!_hasClimate)
		{
			return amount;
		}

		var position = player.transform.position;

		foreach (var zone in Near(position))
		{
			if (zone.Radiation > amount && zone.Contains(position))
			{
				amount = zone.Radiation;
			}
		}

		return amount > 0f ? Radiation.GetRadiationAfterProtection(amount, player.RadiationProtection()) : 0f;
	}

	internal static float GetComfort(BasePlayer player)
	{
		var amount = 0f;

		if (!_hasClimate)
		{
			return amount;
		}

		var position = player.transform.position;

		foreach (var zone in Near(position))
		{
			if (zone.Comfort > amount && zone.Contains(position))
			{
				amount = zone.Comfort;
			}
		}

		return amount;
	}

	internal static float? GetTemperature(BasePlayer player)
	{
		if (!_hasClimate)
		{
			return null;
		}

		var position = player.transform.position;

		foreach (var zone in Near(position))
		{
			if (zone.Temperature != null && zone.Contains(position))
			{
				return zone.Temperature;
			}
		}

		return null;
	}

	/// <summary>Puts the zones of the map in, in one go. Those of plugins stay, which may have been there first.</summary>
	/// <returns>How many of them can be used.</returns>
	internal static int Load(MapZone[] zones)
	{
		_all.RemoveAll(_ofMap.Contains);
		_ofMap = (zones ?? []).Where(x => x is { IsValid: true }).ToArray();
		_all.InsertRange(0, _ofMap);
		var count = _ofMap.Length;
		Refresh();
		return count;
	}

	private static void Clear()
	{
		_ofMap = [];
		_all.Clear();
		Refresh();
	}
}
