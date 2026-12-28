using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using Carbon.Hooks;
using Carbon.Components;
using Carbon.Extensions;
using Facepunch;
using Facepunch.Extend;
using static ConsoleSystem;
using Exception = System.Exception;

namespace Carbon.Hooks;

#pragma warning disable IDE0051

public partial class Category_Static
{
	public partial class Static_RCon
	{
		[HookAttribute.Patch("OnRconCommand", "OnRconCommand", typeof(RCon), "OnCommand", new System.Type[] { typeof(Facepunch.RCon.Command) })]
		[HookAttribute.Options(HookFlags.Static | HookFlags.IgnoreChecksum)]

		[MetadataAttribute.Info("Called when an RCON command is run.")]
		[MetadataAttribute.Parameter("ip", typeof(IPAddress))]
		[MetadataAttribute.Parameter("command", typeof(string))]
		[MetadataAttribute.Parameter("arguments", typeof(string[]))]
		[MetadataAttribute.Return(typeof(void))]

		public class IOnRconCommand : Patch
		{
			internal static string Space = " ";

			/// <summary>The Carbon command RCON is running right now.</summary>
			internal static Carbon.Commands.Command Running;

			public static bool Prefix(RCon.Command cmd)
			{
				if (Community.Runtime == null)
				{
					return true;
				}

				RCon.responseIdentifier = cmd.Identifier;
				RCon.responseConnection = cmd.ConnectionId;
				RCon.isInput = false;

				try
				{
					ConsoleArgEx.TryParseCommand(cmd.Message, out var command, out var parsedArguments);

					var arguments = parsedArguments as string[] ?? parsedArguments.ToStringArray();

					if (Community.Runtime.Config.Aliases.TryGetValue(command, out var alias))
					{
						command = alias;
						cmd.Message = arguments.Length == 0
							? alias
							: string.Concat(alias, " ", string.Join(Space, arguments));
					}

					var consoleArg = new Arg(
						Option.Server.Quiet().FromRconConnection(cmd.ConnectionId, cmd.Ip.ToString(), cmd.Name),
						cmd.Message);

					if (HookCaller.CallStaticHook(3740958730, cmd.Ip, command, arguments) != null)
					{
						return false;
					}

					try
					{
						if (Community.Runtime.CommandManager.Contains(Community.Runtime.CommandManager.RCon, command, out var outCommand))
						{
							Carbon.Plugins.CommandLibrary.FromRcon = Carbon.Commands.Command.FromRcon = true;
							Running = outCommand;

							var views = new StringView[arguments.Length];
							for (var i = 0; i < arguments.Length; i++)
							{
								views[i] = arguments[i];
							}

							consoleArg.Args = views;
							consoleArg.cmd = outCommand.RustCommand;

							var commandArgs = Pool.Get<Carbon.Commands.Command.Args>();
							commandArgs.Token = consoleArg;
							commandArgs.Type = outCommand.Type;
							commandArgs.Arguments = arguments;
							commandArgs.IsRCon = true;
							commandArgs.IsServer = true;
							commandArgs.PrintOutput = consoleArg.Option.PrintOutput;

							Community.Runtime.CommandManager.Execute(outCommand, commandArgs);
							Pool.Free(ref commandArgs);
							return false;
						}
					}
					catch (Exception ex)
					{
						Logger.Error("RconCommand_OnCommand", ex);
					}
				}
				finally
				{
					Carbon.Plugins.CommandLibrary.FromRcon = Carbon.Commands.Command.FromRcon = false;
					Running = null;
					RCon.responseIdentifier = 0;
					RCon.responseConnection = -1;
				}

				return true;
			}
		}
	}
}
