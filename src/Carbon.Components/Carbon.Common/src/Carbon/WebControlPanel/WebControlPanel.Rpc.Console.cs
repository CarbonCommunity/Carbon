using Carbon.Commands;
using Facepunch;
using Facepunch.Math;

namespace Carbon;

public static partial class WebControlPanel
{
	public static readonly uint CONSOLE_LOG = Vault.Pool.Get("RPC_ConsoleLog");

	private const int MaxConsoleInputLength = 8192;

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ConsoleView)]
	private static void RPC_ConsoleTail(BridgeRead read)
	{
		var count = Math.Max(0, Output.HistoryOutput.Count - read.Int32());
		using var logs = Pool.Get<PooledList<Output.Entry>>();
		logs.AddRange(Output.HistoryOutput.Skip(count));
		var write = StartRpcResponse();
		write.WriteObject(logs.Count);
		foreach (var log in logs)
		{
			write.WriteObject(log.Message);
			write.WriteObject(log.Type);
			write.WriteObject(log.Time);
		}
		SendRpcResponse(read.Connection, write);
	}

	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ConsoleInput)]
	private static void RPC_ConsoleInput(BridgeRead read)
	{
		var message = read.String(MaxConsoleInputLength);
		var connection = read.Connection;
		string result = ConsoleSystem.Run(ConsoleSystem.Option.Server.Quiet(), message);
		if (!string.IsNullOrEmpty(result))
		{
			connection.Reply(result);
		}
	}

	/// <summary>Commands the server console can run whose name contains the text, best match first.</summary>
	[WebCall]
	[WebCall.Condition.Permission(PermissionTypes.ConsoleInput)]
	private static void RPC_ConsoleCommands(BridgeRead read)
	{
		var filter = read.String().Trim();
		var maxCount = read.Int32().Clamp(1, 50);

		using var matches = Pool.Get<PooledList<CommandMatch>>();
		if (filter.Length > 0)
		{
			using var names = Pool.Get<PooledHashSet<string>>();
			foreach (var alias in Community.Runtime.Config.Aliases)
			{
				Add(alias.Key, $"Runs {alias.Value}", false);
			}
			foreach (var command in Community.Runtime.CommandManager.RCon)
			{
				if (!command.HasFlag(CommandFlags.Hidden))
				{
					Add(command.Name, command.Help, command.Token is FieldInfo or PropertyInfo);
				}
			}
			foreach (var command in ConsoleSystem.Index.All)
			{
				if (command.Server)
				{
					Add(command.Parent == "global" ? command.Name : command.FullName, command.Description, command.Variable);
				}
			}
			matches.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : string.CompareOrdinal(a.Name, b.Name));

			void Add(string name, string help, bool isVariable)
			{
				var index = name.IndexOf(filter, StringComparison.OrdinalIgnoreCase);
				if (index < 0 || !names.Add(name.ToLowerInvariant()))
				{
					return;
				}
				var rank = index == 0 ? 0 : name[index - 1] == '.' ? 1 : 2;
				matches.Add(new CommandMatch { Name = name, Help = help, IsVariable = isVariable, Rank = rank });
			}
		}

		var write = StartRpcResponse();
		var count = Math.Min(matches.Count, maxCount);
		write.WriteObject(count);
		for (int i = 0; i < count; i++)
		{
			write.WriteObject(matches[i].Name);
			write.WriteObject(matches[i].Help ?? string.Empty);
			write.WriteObject(matches[i].IsVariable);
		}
		SendRpcResponse(read.Connection, write);
	}

	private struct CommandMatch
	{
		public string Name;
		public string Help;
		public bool IsVariable;
		/// <summary>0 starts with the text, 1 has it after a dot, 2 has it anywhere.</summary>
		public int Rank;
	}

	private static void OnLog(string message, string stacktrace, LogType type)
	{
		if (server == null)
		{
			return;
		}
		using var connections = Pool.Get<PooledList<BridgeConnection>>();
		for (int i = 0; i < server.ConnectionsList.Count; i++)
		{
			var connection = server.ConnectionsList[i];
			if (connection.Reference is not Account account || !account.Permissions.console_view)
			{
				continue;
			}
			connections.Add(connection);
		}
		if (connections.Count == 0)
		{
			return;
		}
		var write = StartRpcResponse(CONSOLE_LOG);
		write.WriteObject(message);
		write.WriteObject(Output.LogTypeToString.Get(type));
		write.WriteObject(Epoch.Current);
		SendRpcResponse(connections, write);
	}
}
