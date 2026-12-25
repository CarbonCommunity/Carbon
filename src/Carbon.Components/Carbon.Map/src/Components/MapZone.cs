using Newtonsoft.Json;

namespace Carbon.Components;

/// <summary>What isn't possible in a zone.</summary>
[Flags]
public enum MapZoneRules
{
	None = 0,

	/// <summary>Players can't build or place anything.</summary>
	NoBuild = 1 << 0,

	/// <summary>Players can't hurt each other. It's enough that one of the two is in the zone.</summary>
	NoPvp = 1 << 1,

	/// <summary>Players can't damage what other players built.</summary>
	NoRaid = 1 << 2,

	/// <summary>What players built doesn't decay, and needs no upkeep.</summary>
	NoDecay = 1 << 3,

	/// <summary>Nobody can loot players who are asleep.</summary>
	NoSleeperLoot = 1 << 4,

	/// <summary>Nobody can get into a vehicle, and who drives in has to get out. Helicopters can pass.</summary>
	NoVehicles = 1 << 5,

	/// <summary>Works like the safe zone of the Outpost.</summary>
	SafeZone = 1 << 6
}

public enum MapZoneShape
{
	Sphere,
	Box,

	/// <summary>Any outline, seen from above, from the bottom to the top.</summary>
	Outline
}

public enum MapZoneMarker
{
	None,

	/// <summary>A pin with the name.</summary>
	Name,

	/// <summary>A circle about as large as the zone.</summary>
	Area,
	Both
}

/// <summary>An area with rules. Made in the Map Editor on Carbon's website, or by a plugin with <see cref="MapZones.Add"/>.</summary>
public class MapZone
{
	/// <summary>Zones find each other by it.</summary>
	[JsonProperty("name")] public string Name { get; set; } = string.Empty;

	[JsonIgnore] public MapZoneShape Shape { get; set; }

	/// <summary>The middle of a sphere or box, and where players who are sent here arrive.</summary>
	[JsonIgnore] public Vector3 Position { get; set; }

	/// <summary>Of a sphere.</summary>
	[JsonProperty("radius")] public float Radius { get; set; }

	/// <summary>How wide and how deep a box is.</summary>
	[JsonIgnore] public Vector2 Size { get; set; }

	/// <summary>The degrees a box is turned by, clockwise from above.</summary>
	[JsonProperty("turn")] public float Turn { get; set; }

	/// <summary>The corners of an outline, as X and Z.</summary>
	[JsonIgnore] public Vector2[] Outline { get; set; } = [];

	/// <summary>The lowest height that is part of a box or an outline.</summary>
	[JsonProperty("bottom")] public float Bottom { get; set; }

	/// <summary>The highest height that is part of a box or an outline.</summary>
	[JsonProperty("top")] public float Top { get; set; }

	[JsonIgnore] public MapZoneRules Rules { get; set; }

	/// <summary>How strong the radiation is before clothes help, 0 for none. Rust's monuments have between 2 and 51.</summary>
	[JsonProperty("radiation")] public float Radiation { get; set; }

	/// <summary>How comfortable it is, from 0 to 1. A campfire has 0.5.</summary>
	[JsonProperty("comfort")] public float Comfort { get; set; }

	/// <summary>The degrees it always has. Null leaves it to the weather.</summary>
	[JsonProperty("temperature")] public float? Temperature { get; set; }

	/// <summary>Shown to players who come in.</summary>
	[JsonProperty("enter")] public string EnterMessage { get; set; }

	/// <summary>Shown to players who leave.</summary>
	[JsonProperty("leave")] public string LeaveMessage { get; set; }

	/// <summary>Whether players see the name of the zone above their health as long as they're in it.</summary>
	[JsonProperty("status")] public bool HasStatus { get; set; }

	[JsonIgnore] public MapZoneMarker Marker { get; set; }

	[JsonIgnore] public Color Color { get; set; } = Color.green;

	/// <summary>The name of the zone players are sent to when they stay in this one.</summary>
	[JsonProperty("target")] public string Target { get; set; }

	/// <summary>The seconds they have to stay for it.</summary>
	[JsonProperty("targetSeconds")] public float TargetSeconds { get; set; }

	[JsonProperty("npcs")] public MapZoneNpcs Npcs { get; set; }

	// The way it is in the map file.
	[JsonProperty("shape")] private string ShapeName { set => Shape = Enum.TryParse<MapZoneShape>(value, true, out var shape) ? shape : (MapZoneShape)(-1); }
	[JsonProperty("position")] private float[] PositionValues { set => Position = value is { Length: 3 } ? new Vector3(value[0], value[1], value[2]) : Vector3.zero; }
	[JsonProperty("size")] private float[] SizeValues { set => Size = value is { Length: 2 } ? new Vector2(value[0], value[1]) : Vector2.zero; }
	[JsonProperty("nodes")] private float[][] NodeValues { set => Outline = (value ?? []).Where(x => x is { Length: 3 }).Select(x => new Vector2(x[0], x[2])).ToArray(); }
	[JsonProperty("map")] private string MarkerName { set => Marker = Enum.TryParse<MapZoneMarker>(value, true, out var marker) ? marker : MapZoneMarker.None; }
	[JsonProperty("color")] private string ColorName { set => Color = ColorUtility.TryParseHtmlString(value, out var color) ? color : Color.green; }

	[JsonProperty("rules")]
	private string[] RuleNames
	{
		set
		{
			Rules = MapZoneRules.None;

			foreach (var name in value ?? [])
			{
				// A newer editor may know some this version doesn't.
				if (Enum.TryParse<MapZoneRules>(name, true, out var rule))
				{
					Rules |= rule;
				}
			}
		}
	}

	/// <summary>The ground it covers, as a rectangle along X and Z.</summary>
	[JsonIgnore] public Rect Area { get; private set; }

	private float _sin;
	private float _cos;

	/// <summary>Whether there is anything a player could be in.</summary>
	[JsonIgnore]
	public bool IsValid => Shape switch
	{
		MapZoneShape.Sphere => Radius > 0f,
		MapZoneShape.Box => Size.x > 0f && Size.y > 0f && Top > Bottom,
		MapZoneShape.Outline => Outline is { Length: > 2 } && Top > Bottom,
		_ => false
	};

	/// <summary>Works out what is needed to tell what is in it. <see cref="MapZones.Refresh"/> does this too.</summary>
	internal void Prepare()
	{
		_sin = Mathf.Sin(Turn * Mathf.Deg2Rad);
		_cos = Mathf.Cos(Turn * Mathf.Deg2Rad);

		switch (Shape)
		{
			case MapZoneShape.Sphere:
				Area = new Rect(Position.x - Radius, Position.z - Radius, Radius * 2f, Radius * 2f);
				break;

			case MapZoneShape.Box:
				var width = Mathf.Abs(Size.x * _cos) + Mathf.Abs(Size.y * _sin);
				var depth = Mathf.Abs(Size.x * _sin) + Mathf.Abs(Size.y * _cos);
				Area = new Rect(Position.x - width / 2f, Position.z - depth / 2f, width, depth);
				break;

			case MapZoneShape.Outline:
				var min = Outline[0];
				var max = Outline[0];

				foreach (var corner in Outline)
				{
					min = Vector2.Min(min, corner);
					max = Vector2.Max(max, corner);
				}

				Area = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
				break;
		}
	}

	/// <summary>Whether a place is in the zone.</summary>
	public bool Contains(Vector3 position)
	{
		var x = position.x - Position.x;
		var z = position.z - Position.z;

		if (Shape == MapZoneShape.Sphere)
		{
			var y = position.y - Position.y;
			return x * x + y * y + z * z <= Radius * Radius;
		}

		if (position.y < Bottom || position.y > Top)
		{
			return false;
		}

		if (Shape == MapZoneShape.Box)
		{
			return Mathf.Abs(x * _cos - z * _sin) <= Size.x / 2f && Mathf.Abs(x * _sin + z * _cos) <= Size.y / 2f;
		}

		var isInside = false;

		// A line from here to the side crosses the outline an odd number of times from the inside.
		for (int i = 0, last = Outline.Length - 1; i < Outline.Length; last = i++)
		{
			var from = Outline[last];
			var to = Outline[i];

			if (from.y > position.z != to.y > position.z && position.x < (to.x - from.x) * (position.z - from.y) / (to.y - from.y) + from.x)
			{
				isInside = !isInside;
			}
		}

		return isInside;
	}

	public bool Has(MapZoneRules rules)
	{
		return (Rules & rules) != 0;
	}

	public override string ToString()
	{
		return Name;
	}
}

/// <summary>Scientists or animals that live in a zone.</summary>
public class MapZoneNpcs
{
	[JsonProperty("prefab")] public string Prefab { get; set; }
	[JsonProperty("count")] public int Count { get; set; }

	/// <summary>The minutes until the next one comes after one died. 0 is never.</summary>
	[JsonProperty("respawnMinutes")] public float RespawnMinutes { get; set; }
}
