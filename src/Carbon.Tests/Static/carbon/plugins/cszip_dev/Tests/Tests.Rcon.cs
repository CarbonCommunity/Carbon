using System.Net;
using Carbon.Commands;
using Carbon.Test;

namespace Carbon.Plugins;

public partial class Tests
{
	public class Rcon
	{
		internal static string[] hookArguments;
		internal static bool innerRan;

		[Integrations.Test.Assert]
		public void hook_gets_arguments(Integrations.Test.Assert test)
		{
			hookArguments = null;
			Send("tests.rcon.outer");
			test.IsTrue(hookArguments is { Length: 0 }, "OnRconCommand fires without arguments");

			hookArguments = null;
			Send("tests.rcon.outer one \"two three\"");
			test.IsTrue(hookArguments is ["one", "two three"], "OnRconCommand fires with arguments");
		}

		[Integrations.Test.Assert]
		public void nested_command_runs(Integrations.Test.Assert test)
		{
			innerRan = false;
			Send("tests.rcon.outer");
			test.IsTrue(innerRan, "Carbon command runs from inside an RCON command");
			test.IsFalse(Command.FromRcon, "Command.FromRcon is reset after the command");
			test.IsFalse(CommandLibrary.FromRcon, "CommandLibrary.FromRcon is reset after the command");
		}

		[Integrations.Test.Assert]
		public void rcon_command_replies(Integrations.Test.Assert test)
		{
			test.IsTrue(Reply("tests.rcon.reply") == "replied", "ReplyWith reaches RCON");
			test.IsTrue(Reply("tests.rcon.return") == "returned", "return value reaches RCON");
		}

		private static void Send(string message)
		{
			Facepunch.RCon.OnCommand(new Facepunch.RCon.Command
			{
				Ip = IPAddress.Loopback,
				ConnectionId = 1,
				Name = "tests",
				Message = message
			});
		}

		private static string Reply(string name)
		{
			var manager = Community.Runtime.CommandManager;
			manager.Contains(manager.RCon, name, out var command);
			var args = new Command.Args
			{
				Token = new ConsoleSystem.Arg(ConsoleSystem.Option.Server.Quiet(), name),
				Arguments = [],
				IsRCon = true,
				IsServer = true
			};
			manager.Execute(command, args);
			return args.Reply;
		}
	}

	private object OnRconCommand(IPAddress ip, string command, string[] args)
	{
		if (command == "tests.rcon.outer")
		{
			Rcon.hookArguments = args;
		}
		return null;
	}

	[RConCommand("tests.rcon.outer")]
	private void RconOuter(ConsoleSystem.Arg arg)
	{
		ConsoleSystem.Run(ConsoleSystem.Option.Server, "tests.rcon.inner");
	}

	[ConsoleCommand("tests.rcon.inner")]
	private void RconInner(ConsoleSystem.Arg arg)
	{
		Rcon.innerRan = true;
	}

	[RConCommand("tests.rcon.reply")]
	private void RconReply(ConsoleSystem.Arg arg)
	{
		arg.ReplyWith("replied");
	}

	[RConCommand("tests.rcon.return")]
	private string RconReturn(ConsoleSystem.Arg arg)
	{
		return "returned";
	}
}
