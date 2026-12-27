using Carbon.Modules;
using Carbon.Test;
using static Carbon.Modules.AdminModule;

namespace Carbon.Plugins;

public partial class Tests
{
	public class AdminTabs
	{
		[Integrations.Test.Assert]
		public void admins_keep_separate_tabs(Integrations.Test.Assert test)
		{
			using var alice = new PlayerSession(null);
			using var bob = new PlayerSession(null);

			Check(ConfigurationTab.GetOrCache());
			foreach (var id in new[] { "carbon", "players", "entities", "permissions", "modules", "env", "plugins" })
			{
				Check(AdminModule.Singleton.FindTab(id));
			}

			void Check(Tab tab)
			{
				var first = tab.ForSession(alice);
				test.IsFalse(first == tab.ForSession(bob), $"{tab.Id} is separate for each admin");
				test.IsTrue(first == tab.ForSession(alice), $"{tab.Id} stays the same for one admin");
			}
		}
	}
}
