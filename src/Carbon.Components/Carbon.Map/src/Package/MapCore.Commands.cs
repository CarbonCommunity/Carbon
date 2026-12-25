using Facepunch;

namespace Carbon.Components;

public partial class MapCore
{
	[ConsoleCommand("mapzones", "Prints the zones of the map, their rules and how many players are in them.")]
	[AuthLevel(2)]
	private void PrintMapZones(ConsoleSystem.Arg arg)
	{
		if (MapZones.All.Count == 0)
		{
			arg.ReplyWith("The map has no zones.");
			return;
		}

		using var body = new StringTable("#", "zone", "shape", "place", "rules", "players");
		using var players = Pool.Get<PooledList<BasePlayer>>();
		var count = 1;

		foreach (var zone in MapZones.List)
		{
			players.Clear();
			MapZones.GetPlayers(zone, players);
			body.AddRow($"{count++:n0}", zone.Name, zone.Shape.ToString(), zone.Position.ToString("0"), zone.Rules.ToString(), $"{players.Count:n0}");
		}

		arg.ReplyWith(body.Write(StringTable.FormatTypes.None));
	}
}
