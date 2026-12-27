namespace Carbon.WebPanel;

public partial class WebPanelCore
{
	private const string MapReportCommand = "mapreport";
	private const string MapReportAccess = "mapreports.use";
	private const int MapReportCooldown = 3000;

	private void InstallMapReports()
	{
		var rule = new MapReportRule();
		rule.Register(this);
		cmd.AddChatCommand(MapReportCommand, this, ReportMap, help: "Reports a problem on the map, where you stand and look", cooldown: MapReportCooldown, rules: [rule]);
	}

	private void ReportMap(BasePlayer player, string command, string[] args)
	{
		player.ChatMessage(WebControlPanel.ReportMap(player, string.Join(" ", args)));
	}

	/// <summary>Admins, and players with the access.</summary>
	private class MapReportRule() : AccessAttribute(MapReportAccess)
	{
		public override bool Allows(string playerId)
		{
			return base.Allows(playerId) || ulong.TryParse(playerId, out var id) &&
				(ServerUsers.Is(id, ServerUsers.UserGroup.Owner) || ServerUsers.Is(id, ServerUsers.UserGroup.Moderator));
		}
	}
}
