using Facepunch;

namespace Carbon;

public static partial class WebControlPanel
{
	private enum Presence
	{
		/// <summary>Not on the map.</summary>
		Away,
		Sleeping,
		Online
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PlayersView)]
	private static void RPC_Teams(BridgeRead read)
	{
		using var people = Pool.Get<PooledHashSet<ulong>>();
		var teams = RelationshipManager.ServerInstance?.teams;
		var write = StartRpcResponse();
		write.WriteObject(RelationshipManager.maxTeamSize);
		write.WriteObject(teams?.Count ?? 0);
		if (teams != null)
		{
			foreach (var team in teams.Values)
			{
				write.WriteObject(team.teamID);
				write.WriteObject(team.teamName ?? "");
				write.WriteObject(team.teamLeader);
				write.WriteObject((int)team.teamLifetime);
				WriteIds(write, team.members, people);
				WriteIds(write, team.invites, people);
				people.Add(team.teamLeader);
			}
		}
		WritePeople(write, people);
		SendRpcResponse(read.Connection, write);
	}

	private static void WriteIds(BridgeWrite write, List<ulong> ids, HashSet<ulong> people)
	{
		write.WriteObject(ids.Count);
		for (int i = 0; i < ids.Count; i++)
		{
			write.WriteObject(ids[i]);
			people.Add(ids[i]);
		}
	}

	/// <summary>Names of everyone a message mentions by Steam ID, and whether they are on the server. Goes at the end of it.</summary>
	private static void WritePeople(BridgeWrite write, HashSet<ulong> people)
	{
		people.Remove(0);
		write.WriteObject(people.Count);
		foreach (var steamId in people)
		{
			var player = BasePlayer.FindAwakeOrSleepingByID(steamId);
			write.WriteObject(steamId);
			write.WriteObject(player != null ? player.displayName ?? "" : GetPlayerName(steamId));
			write.WriteObject((int)(player == null ? Presence.Away : player.IsConnected ? Presence.Online : Presence.Sleeping));
		}
	}
}
