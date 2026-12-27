using Facepunch;

namespace Carbon;

/// <summary>
/// Rust's own clans. Their storage can be another server, so everything about them is asynchronous.
/// </summary>
public static partial class WebControlPanel
{
	private const int LeaderRank = 1;
	/// <summary>The most the game returns.</summary>
	private const int MaxRankedClans = 100;
	private const int MaxClanEvents = 100;
	private const double ClansMsPerFrame = 4;

	/// <summary>The ones with the highest score, and every other one that has a player on the map.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PlayersView)]
	private static async void RPC_Clans(BridgeRead read)
	{
		var connection = new PendingConnection(read.Connection);
		try
		{
			using var clans = Pool.Get<PooledList<IClan>>();
			var backend = GetClanBackend();
			if (backend != null)
			{
				using var ids = Pool.Get<PooledHashSet<long>>();
				var ranked = await backend.GetLeaderboard(MaxRankedClans);
				if (ranked.IsSuccess)
				{
					foreach (var entry in ranked.Value)
					{
						ids.Add(entry.ClanId);
					}
				}
				AddClansOf(BasePlayer.activePlayerList, ids);
				AddClansOf(BasePlayer.sleepingPlayerList, ids);
				var budget = new FrameBudget(ClansMsPerFrame);
				foreach (var id in ids)
				{
					if (budget.IsSpent)
					{
						await NextFrame();
						budget.Restart();
					}
					var clan = await backend.Get(id);
					if (clan.IsSuccess)
					{
						clans.Add(clan.Value);
					}
				}
			}

			using var people = Pool.Get<PooledHashSet<ulong>>();
			var write = StartRpcResponse(nameof(RPC_Clans));
			write.WriteObject(backend != null);
			write.WriteObject(clans.Count);
			foreach (var clan in clans)
			{
				WriteClanSummary(write, clan);
				using var leaders = Pool.Get<PooledList<ulong>>();
				foreach (var member in clan.Members)
				{
					if (GetRank(clan, member) == LeaderRank)
					{
						leaders.Add(member.SteamId);
					}
				}
				WriteIds(write, leaders, people);
			}
			WritePeople(write, people);
			connection.Send(write);
		}
		catch (Exception ex)
		{
			Logger.Error("Failed WebControlPanel.RPC_Clans", ex);
		}
	}

	/// <summary>Everything the game shows the members of a clan.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PlayersView)]
	private static async void RPC_ClanDetails(BridgeRead read)
	{
		var connection = new PendingConnection(read.Connection);
		var canSeeChat = Account.HasPermission(read.Connection, PermissionTypes.ChatView);
		try
		{
			var clanId = read.Int64();
			var clan = await FindClan(clanId);
			List<ClanLogEntry> logs = null;
			List<ClanScoreEvent> scores = null;
			List<ClanChatEntry> chat = null;
			if (clan != null)
			{
				// The game only hands these to members who may see them, and leaders always may
				var leader = clan.Members.FirstOrDefault(x => GetRank(clan, x) == LeaderRank).SteamId;
				var foundLogs = await clan.GetLogs(MaxClanEvents, leader);
				logs = foundLogs.IsSuccess ? foundLogs.Value.Entries : null;
				var foundScores = await clan.GetScoreEvents(MaxClanEvents, leader);
				scores = foundScores.IsSuccess ? foundScores.Value.ScoreEvents : null;
				if (canSeeChat)
				{
					var foundChat = await clan.GetChatScrollback();
					chat = foundChat.IsSuccess ? foundChat.Value.Entries : null;
				}
			}

			using var people = Pool.Get<PooledHashSet<ulong>>();
			var write = StartRpcResponse(nameof(RPC_ClanDetails));
			write.WriteObject(clan != null);
			if (clan != null)
			{
				WriteClanSummary(write, clan);
				write.WriteObject(clan.Creator);
				write.WriteObject(clan.Motd ?? "");
				write.WriteObject(clan.MotdTimestamp);
				write.WriteObject(clan.MotdAuthor);
				people.Add(clan.Creator);
				people.Add(clan.MotdAuthor);
				WriteClanRoles(write, clan.Roles);
				WriteClanMembers(write, clan, people);
				WriteClanLogs(write, logs, people);
				WriteClanScores(write, scores, people);
				WriteClanChat(write, chat);
				WritePeople(write, people);
			}
			connection.Send(write);
		}
		catch (Exception ex)
		{
			Logger.Error("Failed WebControlPanel.RPC_ClanDetails", ex);
		}
	}

	/// <summary>The logo as a PNG. Empty without one.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.PlayersView)]
	private static async void RPC_ClanLogo(BridgeRead read)
	{
		var connection = new PendingConnection(read.Connection);
		try
		{
			var clanId = read.Int64();
			var logo = (await FindClan(clanId))?.Logo ?? [];
			var write = StartRpcResponse(nameof(RPC_ClanLogo));
			write.WriteObject(logo.Length);
			write.WriteObject(logo);
			connection.Send(write);
		}
		catch (Exception ex)
		{
			Logger.Error("Failed WebControlPanel.RPC_ClanLogo", ex);
		}
	}

	/// <summary>Null when the server has clans turned off.</summary>
	private static IClanBackend GetClanBackend()
	{
		return ConVar.Clan.enabled && ClanManager.ServerInstance != null ? ClanManager.ServerInstance.Backend : null;
	}

	private static async Task<IClan> FindClan(long clanId)
	{
		if (GetClanBackend() is not { } backend)
		{
			return null;
		}
		var clan = await backend.Get(clanId);
		return clan.IsSuccess ? clan.Value : null;
	}

	private static void AddClansOf(IEnumerable<BasePlayer> players, HashSet<long> ids)
	{
		foreach (var player in players)
		{
			if (player.clanId != 0)
			{
				ids.Add(player.clanId);
			}
		}
	}

	/// <summary>1 for leaders, higher is further down.</summary>
	private static int GetRank(IClan clan, ClanMember member)
	{
		foreach (var role in clan.Roles)
		{
			if (role.RoleId == member.RoleId)
			{
				return role.Rank;
			}
		}
		return int.MaxValue;
	}

	private static void WriteClanSummary(BridgeWrite write, IClan clan)
	{
		var online = 0;
		foreach (var member in clan.Members)
		{
			if (BasePlayer.FindByID(member.SteamId) is { IsConnected: true })
			{
				online++;
			}
		}
		write.WriteObject(clan.ClanId);
		write.WriteObject(clan.Name ?? "");
		write.WriteObject((clan.Color.r << 16) | (clan.Color.g << 8) | clan.Color.b);
		write.WriteObject(clan.Score);
		write.WriteObject(clan.Created);
		write.WriteObject(clan.Members.Count);
		write.WriteObject(clan.MaxMemberCount);
		write.WriteObject(online);
		// Tells the panel when to load it again
		write.WriteObject(clan.Logo?.Length ?? 0);
	}

	private static void WriteClanRoles(BridgeWrite write, IReadOnlyList<ClanRole> roles)
	{
		write.WriteObject(roles.Count);
		foreach (var role in roles)
		{
			write.WriteObject(role.RoleId);
			write.WriteObject(role.Rank);
			write.WriteObject(role.Name ?? "");
			write.WriteObject(role.CanSetMotd);
			write.WriteObject(role.CanSetLogo);
			write.WriteObject(role.CanInvite);
			write.WriteObject(role.CanKick);
			write.WriteObject(role.CanPromote);
			write.WriteObject(role.CanDemote);
			write.WriteObject(role.CanSetPlayerNotes);
			write.WriteObject(role.CanAccessLogs);
			write.WriteObject(role.CanAccessScoreEvents);
		}
	}

	private static void WriteClanMembers(BridgeWrite write, IClan clan, HashSet<ulong> people)
	{
		write.WriteObject(clan.Members.Count);
		foreach (var member in clan.Members)
		{
			write.WriteObject(member.SteamId);
			write.WriteObject(member.RoleId);
			write.WriteObject(member.Joined);
			write.WriteObject(member.LastSeen);
			write.WriteObject(member.Notes ?? "");
			people.Add(member.SteamId);
		}
		write.WriteObject(clan.Invites.Count);
		foreach (var invite in clan.Invites)
		{
			write.WriteObject(invite.SteamId);
			write.WriteObject(invite.Recruiter);
			write.WriteObject(invite.Timestamp);
			people.Add(invite.SteamId);
			people.Add(invite.Recruiter);
		}
	}

	private static void WriteClanLogs(BridgeWrite write, List<ClanLogEntry> logs, HashSet<ulong> people)
	{
		write.WriteObject(logs?.Count ?? 0);
		for (int i = 0; i < (logs?.Count ?? 0); i++)
		{
			var log = logs[i];
			write.WriteObject(log.Timestamp);
			write.WriteObject(log.EventKey ?? "");
			WriteArgument(log.Arg1);
			WriteArgument(log.Arg2);
			WriteArgument(log.Arg3);
			WriteArgument(log.Arg4);
		}

		void WriteArgument(string argument)
		{
			write.WriteObject(argument ?? "");
			if (ulong.TryParse(argument, out var steamId) && steamId.IsSteamId())
			{
				people.Add(steamId);
			}
		}
	}

	private static void WriteClanScores(BridgeWrite write, List<ClanScoreEvent> scores, HashSet<ulong> people)
	{
		write.WriteObject(scores?.Count ?? 0);
		for (int i = 0; i < (scores?.Count ?? 0); i++)
		{
			var score = scores[i];
			write.WriteObject(score.Timestamp);
			write.WriteObject((int)score.Type);
			write.WriteObject(score.Score);
			write.WriteObject(score.Multiplier);
			write.WriteObject(score.SteamId ?? 0ul);
			write.WriteObject(score.OtherSteamId ?? 0ul);
			people.Add(score.SteamId ?? 0);
			people.Add(score.OtherSteamId ?? 0);
		}
	}

	private static void WriteClanChat(BridgeWrite write, List<ClanChatEntry> chat)
	{
		write.WriteObject(chat?.Count ?? 0);
		for (int i = 0; i < (chat?.Count ?? 0); i++)
		{
			write.WriteObject(chat[i].SteamId);
			write.WriteObject(chat[i].Name ?? "");
			write.WriteObject(chat[i].Message ?? "");
			write.WriteObject(chat[i].Time);
		}
	}

	/// <summary>Connections are pooled, so by the time an answer is ready this one can belong to someone else.</summary>
	private readonly struct PendingConnection(BridgeConnection connection)
	{
		private readonly Server owner = server;
		private readonly int id = connection.Id;
		private readonly object account = connection.Reference;

		public void Send(BridgeWrite write)
		{
			if (owner != null && owner == server && owner.Connections.TryGetValue(id, out var current) && current.Reference == account)
			{
				SendRpcResponse(current, write);
				return;
			}
			BridgeWrite.Return(ref write);
		}
	}
}
