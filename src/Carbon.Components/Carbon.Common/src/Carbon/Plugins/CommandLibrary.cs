using Carbon.Commands;
using Facepunch;
using static ConsoleSystem;
using Logger = Carbon.Logger;
using Pool = Facepunch.Pool;

namespace Carbon.Plugins;

/// <summary>
/// Registers chat and console commands for plugins (the "cmd" library).
/// </summary>
public class CommandLibrary
{
	/// <summary>
	/// Command methods whose first parameter is one of these types get the caller converted through the factory
	/// instead of a BasePlayer/Arg. Lets compatibility layers bind their own player abstractions.
	/// </summary>
	public static Dictionary<Type, Func<BasePlayer, object>> CallerFactories { get; } = new();

	private static bool IsCallerParameter(ParameterInfo parameter) => CallerFactories.ContainsKey(parameter.ParameterType);

	private static MethodInfo FindCommandMethod(BaseHookable plugin, string method)
	{
		var methodInfos = plugin.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		var callerMethod = methodInfos.FirstOrDefault(x => x.Name == method && (!x.GetParameters().Any() || x.GetParameters().Any(IsCallerParameter)));
		var consoleMethod = methodInfos.FirstOrDefault(x => x.Name == method && (!x.GetParameters().Any() || x.GetParameters().Any(y => !IsCallerParameter(y))));
		return callerMethod ?? consoleMethod;
	}

	private static object CreateCaller(ParameterInfo[] parameters, BasePlayer player)
	{
		var parameter = parameters.First(IsCallerParameter);
		return CallerFactories[parameter.ParameterType](player);
	}

	public static bool FromRcon
	{
		get; set;
	}

	private static CommandRuleAttribute FindDeniedRule(CommandRuleAttribute[] rules, string playerId)
	{
		if (rules == null)
		{
			return null;
		}

		foreach (var rule in rules)
		{
			var allowed = false;

			foreach (var alternative in rules)
			{
				if (alternative.GetType() == rule.GetType() && alternative.Allows(playerId))
				{
					allowed = true;
					break;
				}
			}

			if (!allowed)
			{
				return rule;
			}
		}

		return null;
	}

	private Func<Carbon.Commands.Command, Carbon.Commands.Command.Args, bool> OnPlayerExecute(bool isChat)
	{
		return (cmd, args) =>
		{
			if (args is PlayerArgs playerArgs && playerArgs != null)
			{
				var player = playerArgs.Player as BasePlayer;
				if (player == null && !args.IsServer && !args.IsRCon) return false;

				var authenticatedCommand = cmd as AuthenticatedCommand;

				if (player != null && authenticatedCommand != null)
				{
					if (FindDeniedRule(authenticatedCommand.Auth.Rules, player.UserIDString) is { } deniedRule)
					{
						if (isChat) player.ChatMessage(Localisation.Get(deniedRule.DeniedPhrase, player.UserIDString));
						else player.ConsoleMessage(Localisation.Get(deniedRule.DeniedPhrase, player.UserIDString));
						return false;
					}

					if (authenticatedCommand.Auth.AuthLevel != -1)
					{
						var hasAuth = player.Connection.authLevel >= authenticatedCommand.Auth.AuthLevel;

						if (!hasAuth)
						{
							if (isChat) player.ChatMessage(Localisation.Get("no_auth", player.UserIDString, authenticatedCommand.Auth.AuthLevel, player.Connection.authLevel));
							else player.ConsoleMessage(Localisation.Get("no_auth", player.UserIDString, authenticatedCommand.Auth.AuthLevel, player.Connection.authLevel));
							return false;
						}
					}

					if (!(Community.Runtime.Config.Misc.BypassAdminCooldowns && player.Connection.authLevel > 1) && CommandCooldowns.IsCooledDown(player, cmd.Name, authenticatedCommand.Auth.Cooldown, out var timeLeft, doCooldownPenalty: authenticatedCommand.Auth.DoCooldownPenalty))
					{
						if (timeLeft < 2f) return false;
						if (isChat) player.ChatMessage(Localisation.Get("cooldown_player", player.UserIDString, TimeEx.Format(timeLeft).ToLower()));
						else player.ConsoleMessage(Localisation.Get("cooldown_player", player.UserIDString, TimeEx.Format(timeLeft).ToLower()));
						return false;
					}
				}
			}

			return true;
		};
	}

	public void AddChatCommand(string command, BaseHookable plugin, Action<BasePlayer, string, string[]> callback, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		var cmd = new Carbon.Commands.Command.Chat
		{
			Name = command,
			Reference = plugin,
			Callback = arg =>
			{
				switch (arg)
				{
					case PlayerArgs playerArgs:
						try { callback?.Invoke(playerArgs.Player as BasePlayer, command, arg.Arguments.ToStringArray()); }
						catch (Exception ex) { Logger.Error($"Failed executing chat command '{command}' in '{plugin.ToPrettyString()}' [callback]", ex.InnerException ?? ex); }
						break;
				}
			},
			Help = help,
			Token = reference,
			Auth = new Carbon.Commands.Command.Authentication
			{
				AuthLevel = authLevel,
				Rules = rules,
				Cooldown = cooldown,
				DoCooldownPenalty = doCooldownPenalty,
			},
			CanExecute = OnPlayerExecute(true)
		};
		cmd.SetFlag(CommandFlags.Hidden, isHidden);
		cmd.SetFlag(CommandFlags.Protected, @protected);

		if (!Community.Runtime.CommandManager.RegisterCommand(cmd, out var reason) && !silent)
		{
			Logger.Warn(reason);
		}
	}
	public void AddChatCommand(string command, BaseHookable plugin, string method, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		var methodInfo = FindCommandMethod(plugin, method);

		AddChatCommand(command, plugin, methodInfo, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, rules);
	}
	public void AddChatCommand(string command, BaseHookable plugin, MethodInfo methodInfo, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		AddChatCommand(command, plugin, (player, cmd, args) =>
		{
			var arguments = Pool.Get<List<object>>();
			var result = (object[])null;
			var arg = (ConsoleSystem.Arg)null;

			try
			{
				var parameters = methodInfo.GetParameters();
				var callerMethod = parameters.Length > 0 && parameters.Any(IsCallerParameter);

				if (parameters.Length > 0)
				{
					if (callerMethod)
					{
						arguments.Add(CreateCaller(parameters, player));
					}
					else
					{
						if (parameters[0].ParameterType == typeof(Arg))
						{
							var fullString = args == null || args.Length == 0 ? string.Empty : string.Join(" ", args);
							var client = player == null ? Option.Unrestricted : Option.Client;
							arg = TypeEx.CreateUninitialized(typeof(Arg)) as Arg;
							if (player != null) client = client.FromConnection(player.net.connection);
							client.FromRcon = FromRcon;
							arg.Option = client;
							arg.FullString = fullString;
							arg.Args = [.. args.Select(x => (StringView)x)];

							arguments.Add(arg);
						}
						else
						{
							arguments.Add(player);
						}
					}

					switch (parameters.Length)
					{
						case 2:
							{
								arguments.Add(cmd);
								break;
							}

						case 3:
							{
								arguments.Add(cmd);
								arguments.Add(args);
								break;
							}
					}

					var currentArgumentCount = arguments.Count;

					if (parameters.Length > currentArgumentCount)
					{
						for (int i = 0; i < parameters.Length - currentArgumentCount; i++)
						{
							arguments.Add(null);
						}
					}

					result = arguments.ToArray();
				}

				methodInfo?.Invoke(plugin, result);
			}
			catch (Exception ex) { Logger.Error($"Failed executing chat command '{command}' in '{plugin.ToPrettyString()}' [callback]", ex.InnerException ?? ex); }

			if (arguments != null)
			{
				Pool.FreeUnmanaged(ref arguments);
			}
			if (result != null)
			{
				Array.Clear(result, 0, result.Length);
			}

			arg = null;
		}, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, rules);
	}
	public void AddConsoleCommand(string command, BaseHookable plugin, Action<BasePlayer, string, string[]> callback, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		{
			var cmd = new Carbon.Commands.Command.ClientConsole
			{
				Name = command,
				Reference = plugin,
				Callback = arg =>
				{
					switch (arg)
					{
						case PlayerArgs playerArgs:
							callback?.Invoke(playerArgs.Player as BasePlayer, command, arg.Arguments.ToStringArray());
							break;
					}
				},
				Help = help,
				Token = reference,
				Auth = new Carbon.Commands.Command.Authentication
				{
					AuthLevel = authLevel,
					Rules = rules,
					Cooldown = cooldown,
					DoCooldownPenalty = doCooldownPenalty,
				},
				CanExecute = OnPlayerExecute(false)
			};
			cmd.SetFlag(CommandFlags.Hidden, isHidden);
			cmd.SetFlag(CommandFlags.Protected, @protected);

			if (!Community.Runtime.CommandManager.RegisterCommand(cmd, out var reason) && !silent)
			{
				Logger.Warn(reason);
			}
		}

		{
			var cmd = new Carbon.Commands.Command.RCon
			{
				Name = command,
				Reference = plugin,
				Callback = arg =>
				{
					callback?.Invoke(null, command, arg.Arguments.ToStringArray());
				},
				Help = help,
				Token = reference,
				CanExecute = OnPlayerExecute(false)
			};
			cmd.SetFlag(CommandFlags.Hidden, isHidden);
			cmd.SetFlag(CommandFlags.Protected, @protected);

			if (!Community.Runtime.CommandManager.RegisterCommand(cmd, out var reason) && !silent)
			{
				Logger.Warn(reason);
			}
		}
	}
	public void AddConsoleCommand(string command, BaseHookable plugin, string method, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		var methodInfo = FindCommandMethod(plugin, method);

		AddConsoleCommand(command, plugin, methodInfo, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, rules);
	}
	public void AddConsoleCommand(string command, BaseHookable plugin, MethodInfo methodInfo, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		AddConsoleCommand(command, plugin, (player, cmd, args) =>
		{
			var arguments = Pool.Get<List<object>>();
			var result = (object[])null;

			try
			{
				var fullString = args == null || args.Length == 0 ? string.Empty : string.Join(" ", args);
				var option = player == null ? Option.Server : Option.Client;
				var arg = TypeEx.CreateUninitialized(typeof(Arg)) as Arg;
				if (player != null) option = option.FromConnection(player.net.connection);
				arg.Option = option;
				arg.FullString = fullString;
				arg.Args = args.ToStringViewArray();
				arg.cmd = Community.Runtime.CommandManager.Find(command)?.RustCommand;

				try
				{
					var parameters = methodInfo.GetParameters();
					var callerMethod = parameters.Length > 0 && parameters.Any(IsCallerParameter);

					if (parameters.Length > 0)
					{
						if (callerMethod)
						{
							arguments.Add(CreateCaller(parameters, player));

							switch (parameters.Length)
							{
								case 2:
									{
										arguments.Add(cmd);
										break;
									}

								case 3:
									{
										arguments.Add(cmd);
										arguments.Add(args);
										break;
									}
							}
						}
						else
						{
							var primaryParameter = parameters[0].ParameterType;

							arguments.Add(primaryParameter == typeof(BasePlayer) ? player : arg);

							if (primaryParameter == typeof(BasePlayer))
							{
								switch (parameters.Length)
								{
									case 2:
										{
											arguments.Add(cmd);
											break;
										}

									case 3:
										{
											arguments.Add(cmd);
											arguments.Add(args);
											break;
										}
								}
							}
							else
							{
								for (int i = 1; i < parameters.Length; i++)
								{
									arguments.Add(null);
								}
							}
						}
					}

					result = arguments.ToArray();

					// OnConsoleCommand / OnServerCommand
					if (HookCaller.CallStaticHook(39952195, arg) == null && HookCaller.CallStaticHook(2535152661, arg) == null)
					{
						methodInfo?.Invoke(plugin, result);

						if (!string.IsNullOrEmpty(arg.Reply) && option.PrintOutput)
						{
							if (player != null) player.ConsoleMessage(arg.Reply);
							else if (FromRcon) Facepunch.RCon.OnMessage(arg.Reply, string.Empty, Engine.LogType.Log);
							else Logger.Log(arg.Reply);
						}
					}
				}
				catch (Exception ex) { Logger.Error($"Failed executing console command '{command}' in '{plugin.ToPrettyString()}' [callback]", ex.InnerException ?? ex); }
			}
			catch (TargetParameterCountException) { }
			catch (Exception ex) { Logger.Error ( $"Failed executing console command '{command}' in '{plugin.ToPrettyString ()}' [internal]", ex.InnerException ?? ex ); }

			Pool.FreeUnmanaged(ref arguments);

			if (result != null)
			{
				Array.Clear(result, 0, result.Length);
			}
		}, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, rules);
	}
	public void AddConsoleCommand(string command, BaseHookable plugin, Func<Arg, bool> callback, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = false, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		{
			var cmd = new Carbon.Commands.Command.ClientConsole
			{
				Name = command,
				Reference = plugin,
				Callback = args =>
				{
					if (!args.Tokenize(out Arg arg))
					{
						return;
					}
					callback?.Invoke(arg);
					args.Reply = arg.Reply;
					args.PrintOutput = arg.Option.PrintOutput;
				},
				Help = help,
				Token = reference,
				Auth = new Carbon.Commands.Command.Authentication
				{
					AuthLevel = authLevel,
					Rules = rules,
					Cooldown = cooldown,
					DoCooldownPenalty = doCooldownPenalty,
				},
				CanExecute = OnPlayerExecute(false)
			};
			cmd.SetFlag(CommandFlags.Hidden, isHidden);
			cmd.SetFlag(CommandFlags.Protected, @protected);

			if (!Community.Runtime.CommandManager.RegisterCommand(cmd, out var reason) && !silent)
			{
				Logger.Warn(reason);
			}
		}

		{
			var cmd = new Carbon.Commands.Command.RCon
			{
				Name = command,
				Reference = plugin,
				Callback = args =>
				{
					if (!args.Tokenize(out Arg arg))
					{
						return;
					}

					args.PrintOutput = arg.Option.PrintOutput;
					callback?.Invoke(arg);
					args.Reply = arg.Reply;
				},
				Help = help,
				Token = reference,
				CanExecute = OnPlayerExecute(false)
			};
			cmd.SetFlag(CommandFlags.Hidden, isHidden);
			cmd.SetFlag(CommandFlags.Protected, @protected);

			if (!Community.Runtime.CommandManager.RegisterCommand(cmd, out var reason) && !silent)
			{
				Logger.Warn(reason);
			}
		}
	}
	/// <summary>Registers the same command for chat and console.</summary>
	public void AddCommand(string command, BaseHookable plugin, string method, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = true, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		AddChatCommand(command, plugin, method, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, rules);
		AddConsoleCommand(command, plugin, method, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, rules);
	}
	public void AddCommand(string command, BaseHookable plugin, Action<BasePlayer, string, string[]> callback, string help = null, object reference = null, int authLevel = -1, int cooldown = 0, bool isHidden = false, bool @protected = false, bool silent = true, bool doCooldownPenalty = false, CommandRuleAttribute[] rules = null)
	{
		AddChatCommand(command, plugin, callback, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, rules);
		AddConsoleCommand(command, plugin, callback, help, reference, authLevel, cooldown, isHidden, @protected, silent, doCooldownPenalty, rules);
	}

	public void RemoveChatCommand(string command, BaseHookable plugin = null)
	{
		Community.Runtime.CommandManager.ClearCommands(cmd => cmd.Name == command && (plugin == null || cmd.Reference == plugin));
	}
	public void RemoveConsoleCommand(string command, BaseHookable plugin = null)
	{
		Community.Runtime.CommandManager.ClearCommands(cmd => cmd.Name == command && (plugin == null || cmd.Reference == plugin));
	}
}
