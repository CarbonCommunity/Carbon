using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Carbon.Commands;
using Carbon.Hooks;
using Carbon.Extensions;
using Facepunch;
using Facepunch.Extend;
using static ConsoleSystem;
using Command = Carbon.Commands.Command;

namespace Carbon.Hooks;

#pragma warning disable IDE0051
#pragma warning disable IDE0060

public partial class Category_Static
{
	public partial class Static_ConsoleSystem
	{
		[HookAttribute.Patch("OnConsoleCommand", "OnConsoleCommand", typeof(ConsoleSystem), nameof(RunWithResult), [typeof(Option), typeof(string), typeof(object[])])]
		[HookAttribute.Options(HookFlags.Static | HookFlags.IgnoreChecksum)]

		[MetadataAttribute.Info("Called whenever a Carbon server command is called.")]
		[MetadataAttribute.Return(typeof(void))]

		public class IOnConsoleCommand : Patch
		{
			private static string Space = " ";
			private static readonly string[] Filters = ["no_input"];

			public static bool Prefix(ref CommandResult __result, Option options, ref string strCommand, object[] args)
			{
				if (Community.Runtime == null || Filters.Contains(strCommand))
				{
					return true;
				}

				try
				{
					if (!ConsoleArgEx.TryParseCommand(strCommand, args, out var command, out var arguments))
					{
						__result = new CommandResult(CommandResultType.CommandNotFound, null, null);
						return false;
					}

					var connection = options.Connection;
					var player = connection?.player as BasePlayer;
					var isServer = connection == null;
					var commands = isServer ? Community.Runtime.CommandManager.RCon : Community.Runtime.CommandManager.ClientConsole;

					if (Community.Runtime.Config.Aliases.TryGetValue(command, out var alias))
					{
						command = alias;
						strCommand = arguments.Length == 0 ? alias : $"{alias} {string.Join(Space, arguments)}";
					}

					if (Community.Runtime.CommandManager.Contains(commands, command, out var commandInstance))
					{
						if (commandInstance == Static_RCon.IOnRconCommand.Running && ConsoleSystem.Index.Server.Find(command) != null)
						{
							return true;
						}

						if (!isServer && player == null)
						{
							__result = new CommandResult(CommandResultType.CommandNotFound, null, null);
							return false;
						}

						var argString = " ";
						if (args != null && args.Length > 0)
						{
							for (int i = 0; i < args.Length; i++)
							{
								argString += args[i].ToString();
								if (i < args.Length - 1)
								{
									argString += " ";
								}
							}
						}
					
						var arg = new Arg(options, strCommand + argString);
						arg.cmd = commandInstance.RustCommand;
						arg.Invalid = false;

						var commandArgs = Facepunch.Pool.Get<PlayerArgs>();
						commandArgs.Token = arg;
						commandArgs.Type = commandInstance.Type;
						commandArgs.Arguments = arguments;
						commandArgs.Player = player;
						commandArgs.IsServer = isServer;
						commandArgs.PrintOutput = options.PrintOutput || player != null;

						Community.Runtime.CommandManager.Execute(commandInstance, commandArgs);
						__result = new CommandResult(CommandResultType.Success, arg.Reply, arg.cmd);
						Facepunch.Pool.Free(ref commandArgs);
						return false;
					}

					if (Community.Runtime.Config.Logging.CommandSuggestions)
					{
						if (player != null && !player.IsAdmin)
						{
							return true;
						}

						if (ConsoleSystem.Index.Server.Find(command) != null)
						{
							return true;
						}
					}
				}
				catch (Exception exception)
				{
					Logger.Error($"Failed ConsoleSystem.Run [{strCommand}] [{string.Join(" ", args)}]", exception);
				}

				return true;
			}
		}
	}
}
