#if !TESTS_NO_PERMISSION || !TESTS_NO_PERMISSION_SQL_MIGRATION
using System.Collections.Generic;
using Carbon.Modules;
using Carbon.Test;
using Oxide.Core.Libraries;
using static Carbon.Modules.AdminModule;

namespace Carbon.Plugins;

public partial class Tests
{
	private static void SearchPlayers(PlayerSession session, string filter)
	{
		var input = (Tab.OptionInput)session.SelectedTab.Columns[1].Find(row => row is Tab.OptionInput);
		input.Callback(session, new object[] { filter });
	}

#if !TESTS_NO_PERMISSION
	public class PermissionTab
	{
		[Integrations.Test.Assert]
		public void saved_players_are_paged_and_selected_per_admin(Integrations.Test.Assert test)
		{
			var users = singleton.permission.userdata;
			var saved = new List<string>();
			var permissions = AdminModule.Singleton.FindTab("permissions");
			using var alice = new PlayerSession(null);
			using var bob = new PlayerSession(null);
			using var first = alice.SelectedTab = permissions.ForSession(alice);
			using var second = bob.SelectedTab = permissions.ForSession(bob);
			try
			{
				var expected = new HashSet<string>();
				for (var i = 0; i < 102; i++)
				{
					AddUser("PanelTwin");
					expected.Add($"PanelTwin ({saved[i]})");
				}

				first.OnChange(alice, first);
				second.OnChange(bob, second);
				var rows = first.Columns[1];
				test.IsFalse(rows.Exists(row => row.Name.Contains("PanelTwin")), "unfiltered list excludes saved users");
				SearchPlayers(alice, "panelTwin");
				var more = rows.Find(row => row.Name == "Show More") as Tab.OptionButton;
				if (!test.IsNotNull(more, "more saved users available")) return;
				test.IsTrue(rows.FindAll(row => row.Name.StartsWith("PanelTwin")).Count == 100, "first batch contains 100 players");

				AddUser("JoinedDuringSearch");
				more.Callback(alice);
				var results = rows.FindAll(row => row is Tab.OptionButton);
				test.IsTrue(results.Count == expected.Count && expected.SetEquals(results.ConvertAll(row => row.Name)),
					"each matching saved player appears once after a write");

				SearchPlayers(alice, saved[0]);
				SearchPlayers(bob, saved[1]);
				SelectResult(alice);
				SelectResult(bob);
				test.IsTrue(alice.SelectedTab.Columns[2].Exists(row => row.Name == saved[0]), "first admin still editing first player");
				test.IsTrue(bob.SelectedTab.Columns[2].Exists(row => row.Name == saved[1]), "second admin editing second player");
			}
			finally
			{
				for (var i = 0; i < saved.Count; i++) users.Remove(saved[i]);
			}

			void AddUser(string name)
			{
				var id = (76561198159000000UL + (ulong)saved.Count).ToString();
				users.Add(id, new UserData { LastSeenNickname = name });
				saved.Add(id);
			}

			void SelectResult(PlayerSession session)
			{
				var results = session.SelectedTab.Columns[1].FindAll(row => row is Tab.OptionButton);
				if (test.IsTrue(results.Count == 1, "exact ID returns a single player"))
				{
					((Tab.OptionButton)results[0]).Callback(session);
				}
			}
		}
	}
#endif
}
#endif
