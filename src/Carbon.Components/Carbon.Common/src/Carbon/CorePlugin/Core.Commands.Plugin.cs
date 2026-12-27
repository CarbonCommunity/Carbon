using System.Text;
using Carbon.Commands;
using Carbon.Events;
using Facepunch;

namespace Carbon.Core;

public partial class CorePlugin
{
	[ConsoleCommand("plugins", "Prints the list of mods and their loaded plugins. Eg. c.plugins [-j|--j|-json|-abc|--json|-t|-m|-f|-ls] [-asc]")]
	[AuthLevel(2)]
	private void Plugins(ConsoleSystem.Arg arg)
	{
		if (!arg.IsPlayerCalledOrAdmin()) return;

		var mode = arg.GetString(0);
		var flip = arg.GetString(0).Equals("-asc") || arg.GetString(1).Equals("-asc");
		var ignoredPlugins = Community.Runtime.PluginSources.All.SelectMany(x => x.IgnoreList);

		switch (mode)
		{
			case "-j":
			case "--j":
			case "-json":
			case "--json":
				arg.ReplyWith(new
				{
					Plugins = ModLoader.Packages,
					Unloaded = ignoredPlugins,
					Failed = ModLoader.FailedCompilations.Values.Where(x => x.HasFailed())
				});
				break;

			default:
				{
					using var body = new StringTable("#", "package", "author", "version", "hook time", "hook fires", "hook memory", "hook lag", "hook exceptions", "compile time", "uptime");
					var count = 1;

					foreach (var mod in ModLoader.Packages)
					{
						body.AddRow($"{count:n0}",
							$"{mod.Name}{(mod.Plugins.Count >= 1 ? $" ({mod.Plugins.Count:n0})" : string.Empty)}",
							string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
							string.Empty, string.Empty, string.Empty);

						IEnumerable<Plugin> array = mode switch
						{
							"-abc" => mod.Plugins.OrderBy(x => x.Name),
							"-t" => (flip
								? mod.Plugins.OrderBy(x => x.TotalHookTime)
								: mod.Plugins.OrderByDescending(x => x.TotalHookTime)),
							"-m" => (flip
								? mod.Plugins.OrderBy(x => x.TotalMemoryUsed)
								: mod.Plugins.OrderByDescending(x => x.TotalMemoryUsed)),
							"-f" => (flip
								? mod.Plugins.OrderBy(x => x.TotalHookFires)
								: mod.Plugins.OrderByDescending(x => x.TotalHookFires)),
							"-ls" => (flip
								? mod.Plugins.OrderBy(x => x.TotalHookLagSpikes)
								: mod.Plugins.OrderByDescending(x => x.TotalHookLagSpikes)),
							_ => (flip ? mod.Plugins.AsEnumerable().Reverse() : mod.Plugins.AsEnumerable())
						};

						foreach (var plugin in array)
						{
							body.AddRow(string.Empty, plugin.Title, plugin.Author, $"v{plugin.Version}",
								plugin.TotalHookTime.TotalMilliseconds == 0 ? string.Empty : $"{plugin.TotalHookTime.TotalMilliseconds:0}ms",
								plugin.TotalHookFires == 0 ? string.Empty : $"{plugin.TotalHookFires:n0}",
								plugin.TotalMemoryUsed == 0 ? string.Empty : $"{ByteEx.Format(plugin.TotalMemoryUsed, shortName: true, stringFormat: "{0}{1}").ToLower()}",
								plugin.TotalHookLagSpikes == 0 ? string.Empty : $"{plugin.TotalHookLagSpikes:n0}",
								plugin.TotalHookExceptions == 0 ? string.Empty : $"{plugin.TotalHookExceptions:n0}",
								plugin.IsPrecompiled
									? string.Empty
									: $"{plugin.CompileTime.TotalMilliseconds:0}ms [{plugin.InternalCallHookGenTime.TotalMilliseconds:0}ms]",
								$"{TimeEx.Format(plugin.Uptime)}");
						}

						count++;
					}

					using var unloaded = new StringTable("*", $"unloaded plugins ({ignoredPlugins.Count():n0})");

					foreach (var unloadedPlugin in ignoredPlugins)
					{
						unloaded.AddRow(string.Empty, Path.GetFileName(unloadedPlugin));
					}

					using var failed = new StringTable("*", $"failed plugins ({ModLoader.FailedCompilations.Count(x => x.Value.HasFailed()):n0})", "line", "stacktrace");

					foreach (var compilation in ModLoader.FailedCompilations.Values)
					{
						if (!compilation.HasFailed())
						{
							continue;
						}

						var firstError = compilation.Errors[0];

						SplitMessageUp(true, failed, compilation, firstError, 0);

						foreach (var error in compilation.Errors.Skip(1))
						{
							SplitMessageUp(true, failed, compilation, error, 0);
						}

						static void SplitMessageUp(bool initial, StringTable table, ModLoader.CompilationResult compilation, ModLoader.Trace trace, int skip)
						{
							const int size = 150;

							var isAboveSize = (trace.Message.Length - skip) > size;

							table.AddRow(
								string.Empty,
								initial ? Path.GetFileName(compilation.File) : string.Empty,
								isAboveSize || initial ? $"{trace.Line}:{trace.Column}" : string.Empty,
								$"{trace.Message.Substring(skip, size.Clamp(0, trace.Message.Length - skip))}{(isAboveSize ? "..." : string.Empty)}");

							if (isAboveSize)
							{
								SplitMessageUp(false, table, compilation, trace, skip + size);
							}
						}
					}

					arg.ReplyWith($"{body.Write(StringTable.FormatTypes.None)}\n{unloaded.Write(StringTable.FormatTypes.None)}\n{failed.Write(StringTable.FormatTypes.None)}");
					break;
				}
		}
	}

	/// <summary>If the name was listed after the * of c.reload, c.load or c.unload.</summary>
	private static bool IsExcepted(ConsoleSystem.Arg arg, string name)
	{
		for (int i = 1; i < arg.Args.Length; i++)
		{
			if (arg.GetString(i).Equals(name, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		return false;
	}

	private static bool IsExcepted(ConsoleSystem.Arg arg, Plugin plugin)
	{
		return IsExcepted(arg, plugin.Name) || IsExcepted(arg, plugin.Source?.Key);
	}

	[ConsoleCommand("reload", "Reloads all or specific plugins. E.g 'c.reload * <except[]>' to reload everything, 'c.reload PluginA [PluginB..]' to reload multiple..")]
	[AuthLevel(2)]
	private void Reload(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs())
		{
			return;
		}

		ProcessableFilesLookup();

		var name = arg.GetFullString();
		switch (arg.GetString(0))
		{
			case "*":
			{
				using var plugins = Pool.Get<PooledList<Plugin>>();
				ModLoader.Packages.GetAllHookables(plugins, true);

				foreach (var plugin in plugins)
				{
					// Reloading a plugin also unloads the ones that require it, and those come back on their own
					if (IsExcepted(arg, plugin) || !plugin.IsLoaded)
					{
						continue;
					}

					Puts($"Processing {plugin}");
					ProcessInput(plugin.Name, false);
				}

				ModLoader.OnPluginProcessFinished();
				break;
			}
			default:
				if (name.Contains(' '))
				{
					for(int i = 0; i < arg.Args.Length; i++)
					{
						ProcessInput(arg.GetString(i), true);
					}
				}
				else
				{
					ProcessInput(name, true);
				}

				// Ignored or previously failed units get a clean recompile
				static bool ProcessSource(ProcessableFile file, PluginSource source)
				{
					if (source.IgnoreList.Contains(file.Path) || ModLoader.GetCompilationResult(file.Path).HasFailed() ||
					    source.Get(file.Id)?.Loader is { HasFinished: true, HasReplaced: false })
					{
						source.ClearIgnore(file.Path);
						source.Prepare(file.Id, file.Path);
						return true;
					}
					return false;
				}

				static void ProcessInput(string name, bool isLast)
				{
					var file = FindPluginFile(name);
					var plugin = ModLoader.FindPlugin(name);
					var source = file.Source;

					if (file.IsValid)
					{
						if (ProcessSource(file, source))
						{
							return;
						}

						if (plugin != null && !plugin.IsPrecompiled)
						{
							if (!plugin.HasInitialized)
							{
								return;
							}

							if (plugin.Source is { IsReplacing: true })
							{
								return;
							}

							if (!Community.Runtime.Config.Watchers.ScriptWatchers)
							{
								source.ClearIgnore(file.Path);
								source.Prepare(file.Id, file.Path);
								return;
							}

							if (Assemblies.Plugins.Get(plugin.Name) is Assemblies.RuntimeAssembly pluginAssembly &&
							    Community.Runtime.MonoProfilerConfig.IsWhitelisted(Profiler.MonoProfilerConfig.ProfileTypes.Plugin, plugin.Name) != pluginAssembly.IsProfiledAssembly)
							{
								plugin.Source?.MarkDirty();
								return;
							}

							var hooks = Pool.Get<List<uint>>();
							var hookMethods = Pool.Get<List<HookMethodAttribute>>();
							var pluginReferences = Pool.Get<List<PluginReferenceAttribute>>();
							var requires = Pool.Get<List<Plugin>>();
							var pluginSource = plugin.Source;
							var methods = plugin.Methods;
							hooks.AddRange(plugin.Hooks);
							hookMethods.AddRange(plugin.HookMethods);
							pluginReferences.AddRange(plugin.PluginReferences);
							requires.AddRange(plugin.Requires);

							ModLoader.UninitializePlugin(plugin);
							ModLoader.InitializePlugin(plugin.GetType(), out var newPlugin, plugin.Package, p =>
							{
								p.IsCorePlugin = plugin.IsCorePlugin;
								p.HasConditionals = plugin.HasConditionals;
								p.IsExtension = plugin.IsExtension;

								p.Hooks = [.. hooks];
								p.HookMethods = [.. hookMethods];
								p.PluginReferences = [.. pluginReferences];
								p.Methods = methods;
								p.Requires = [.. requires];

								p.Source = pluginSource;
								p.CompileTime = plugin.CompileTime;
								p.InternalCallHookGenTime = plugin.InternalCallHookGenTime;
								p.InternalCallHookSource = plugin.InternalCallHookSource;
								p.FilePath = plugin.FilePath;
								p.FileName = plugin.FileName;
							});

							if (pluginSource?.Loader?.Scripts?.Find(x => x.Instance == plugin) is { } script)
							{
								script.Instance = newPlugin;
							}

							Pool.FreeUnmanaged(ref hooks);
							Pool.FreeUnmanaged(ref hookMethods);
							Pool.FreeUnmanaged(ref pluginReferences);
							Pool.FreeUnmanaged(ref requires);

							var eventArg = Pool.Get<CarbonEventArgs>();
							eventArg.Init(newPlugin);
							Community.Runtime.Events.Trigger(CarbonEvent.PluginPreload, eventArg);
							Pool.Free(ref eventArg);

							InternalApplyAllPluginReferences();

							if (isLast && Community.Runtime.PluginSources.AllComplete)
							{
								ModLoader.OnPluginProcessFinished();
							}

							// OnPluginLoaded
							HookCaller.CallStaticHook(3051933177, newPlugin);

							return;
						}
					}

					if (plugin == null)
					{
						LoadPluginFile(name);
					}
					else if (plugin.IsPrecompiled)
					{
						Logger.Warn($"Plugin {name} is a precompiled plugin which can only be reloaded programmatically.");
					}
				}
				break;
		}
	}

	[ConsoleCommand("load", "Loads all mods and/or plugins. E.g 'c.load * <except[]>' to load everything, 'c.load PluginA [PluginB..]' to load multiple.")]
	[AuthLevel(2)]
	internal void LoadPlugin(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs(1))
		{
			Logger.Warn("You must provide the name of a plugin or use * to load all plugins.");
			return;
		}

		ProcessableFilesLookup();

		var name = arg.GetFullString();
		switch (arg.GetString(0))
		{
			case "*":
				foreach (var source in Community.Runtime.PluginSources.All)
				{
					source.IgnoreList.RemoveAll(x => !IsExcepted(arg, source.GetKey(x)));
				}

				foreach (var plugin in ProcessableFiles)
				{
					var source = plugin.Source;
					if (source.Get(plugin.Id) is { IsActive: true })
					{
						continue;
					}
					if (IsExcepted(arg, plugin.Id))
					{
						// Or a plugin it requires would start it
						source.Ignore(plugin.Path);
						continue;
					}
					source.Prepare(plugin.Id, plugin.Path);
				}
				break;
			default:
				if (name.Contains(' '))
				{
					for(int i = 0; i < arg.Args.Length; i++)
					{
						LoadPluginFile(arg.GetString(i));
					}
				}
				else
				{
					LoadPluginFile(name);
				}
				break;

		}
	}

	private static void LoadPluginFile(string name)
	{
		var path = FindPluginFile(name);
		if (path.IsValid)
		{
			path.Source.ClearIgnore(path.Path);
			path.Source.Prepare(path.Id, path.Path);
			Logger.Warn($"Requested '{path.Id}' for compilation");
			return;
		}

		Logger.Warn($"Plugin {name} was not found or was typed incorrectly.");
	}

	[ConsoleCommand("unload", "Unloads all mods and/or plugins. E.g 'c.unload * <except[]>' to unload everything, 'c.unload PluginA [PluginB..]' to unload multiple. They'll be marked as 'ignored'.")]
	[AuthLevel(2)]
	private void UnloadPlugin(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs(1))
		{
			Logger.Warn("You must provide the name of a plugin or use * to unload all plugins.");
			return;
		}

		ProcessableFilesLookup();

		var name = arg.GetFullString();
		switch (arg.GetString(0))
		{
			case "*":
			{
				{
					using var plugins = Pool.Get<PooledList<Plugin>>();
					ModLoader.Packages.GetAllHookables(plugins, true);

					var except = plugins.Where(x => x.Source != null && IsExcepted(arg, x)).Select(x => x.Source.File)
						.Concat(ProcessableFiles.Where(x => IsExcepted(arg, x.Id)).Select(x => x.Path)).ToArray();

					foreach (var source in Community.Runtime.PluginSources.All)
					{
						source.Clear(except);
					}

					plugins.Clear();
					ModLoader.Packages.GetAllHookables(plugins, true);

					for(int i = 0; i < plugins.Count; i++)
					{
						var plugin = plugins[i];
						if (IsExcepted(arg, plugin))
						{
							continue;
						}
						if (plugin.Requires is { Length: > 0 })
						{
							continue;
						}
						ModLoader.UninitializePlugin(plugin);
						(plugin.Source?.Source ?? Community.Runtime.PluginSources.Scripts).Ignore(plugin.Name);
					}
				}
				break;
			}
			default:
				if (name.Contains(' '))
				{
					for(int i = 0; i < arg.Args.Length; i++)
					{
						ProcessInput(arg.GetString(i), arg);
					}
				}
				else
				{
					ProcessInput(name, arg);
				}

				static void ProcessInput(string name, ConsoleSystem.Arg arg)
				{
					var path = FindPluginFile(name);

					if (path.IsValid)
					{
						path.Source.Ignore(path.Path);
					}

					var plugin = ModLoader.FindPlugin(name);

					if(plugin != null)
					{
						ModLoader.UninitializePlugin(plugin);
					}
					else
					{
						arg.ReplyWith($"Couldn't find a plugin with that name: {name}");
					}
				}
				break;
		}
	}

	[ConsoleCommand("plugininfo", "Prints advanced information about a currently loaded plugin. From hooks, hook times, hook memory usage and other things.")]
	[AuthLevel(2)]
	private void PluginInfo(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs(1))
		{
			Logger.Warn("You must provide the name of a plugin to print plugin advanced information.");
			return;
		}

		var name = arg.GetString(0).ToLower();
		var mode = arg.GetString(1);
		var flip = arg.GetString(2).Equals("-asc");
		var plugin = ModLoader.Packages.FindPlugin(name);
		var count = 1;

		if (plugin == null)
		{
			arg.ReplyWith("Couldn't find that plugin.");
			return;
		}

		using (var table = new StringTable(string.Empty, "id", "hook", "time", "fires", "memory", "lag", "exceptions", "subscribed", "async / hooks"))
		{
			IEnumerable<List<CachedHook>> array = mode switch
			{
				"-t" => (flip ? plugin.HookPool.OrderBy(x => x.Value.Hooks.Sum(x => x.HookTime.TotalMilliseconds)) : plugin.HookPool.OrderByDescending(x => x.Value.Hooks.Sum(x => x.HookTime.TotalMilliseconds))).Select(x => x.Value.Hooks),
				"-m" => (flip ? plugin.HookPool.OrderBy(x => x.Value.Hooks.Sum(x => x.MemoryUsage)) : plugin.HookPool.OrderByDescending(x => x.Value.Hooks.Sum(x => x.MemoryUsage))).Select(x => x.Value.Hooks),
				"-f" => (flip ? plugin.HookPool.OrderBy(x => x.Value.Hooks.Sum(x => x.TimesFired)) : plugin.HookPool.OrderByDescending(x => x.Value.Hooks.Sum(x => x.TimesFired))).Select(x => x.Value.Hooks),
				"-ls" => (flip ? plugin.HookPool.OrderBy(x => x.Value.Hooks.Sum(x => x.LagSpikes)) : plugin.HookPool.OrderByDescending(x => x.Value.Hooks.Sum(x => x.LagSpikes))).Select(x => x.Value.Hooks),
				"-ex" => (flip ? plugin.HookPool.OrderBy(x => x.Value.Hooks.Sum(x => x.Exceptions)) : plugin.HookPool.OrderByDescending(x => x.Value.Hooks.Sum(x => x.Exceptions))).Select(x => x.Value.Hooks),
				_ => plugin.HookPool.Select(x => x.Value.Hooks)
			};

			foreach (var hook in array)
			{
				if (hook.Count == 0)
				{
					continue;
				}

				var current = hook[0];
				var hookName = current.Method.Name;

				var hookId = HookStringPool.GetOrAdd(hookName);

				if (!plugin.Hooks.Contains(hookId))
				{
					continue;
				}

				var hookTime = hook.Sum(x => x.HookTime.TotalMilliseconds);
				var hookMemoryUsage = hook.Sum(x => x.MemoryUsage);
				var hookCount = hook.Count;
				var hookAsyncCount = hook.Count(x => x.IsAsync);
				var hookTimesFired = hook.Sum(x => x.TimesFired);
				var hookLagSpikes = hook.Sum(x => x.LagSpikes);
				var hookExceptions = hook.Sum(x => x.Exceptions);

				table.AddRow(string.Empty,
					hookId,
					$"{hookName}",
					hookTime == 0 ? string.Empty : $"{hookTime:0}ms",
					hookTimesFired == 0 ? string.Empty : $"{hookTimesFired:n0}",
					hookMemoryUsage == 0 ? string.Empty : $"{ByteEx.Format(hookMemoryUsage, shortName: true).ToLower()}",
					hookLagSpikes == 0 ? string.Empty : $"{hookLagSpikes:n0}",
					hookExceptions == 0 ? string.Empty : $"{hookExceptions:n0}",
					!plugin.IgnoredHooks.Contains(hookId) ? "*" : string.Empty,
					$"{hookAsyncCount:n0} / {hookCount:n0}");

				count++;
			}

			var builder = Pool.Get<StringBuilder>();

			builder.AppendLine($"{plugin.Name} v{plugin.Version} by {plugin.Author}{(plugin.IsCorePlugin ? $" [core]" : string.Empty)}");
			builder.AppendLine($"  Path:                   {plugin.FilePath}");
			builder.AppendLine($"  Compile Time:           {plugin.CompileTime.TotalMilliseconds:0}ms{(plugin.IsPrecompiled ? " [precompiled]" : string.Empty)}{(plugin.IsExtension ? " [ext]" : string.Empty)}");
			builder.AppendLine($"  Int.CallHook Gen Time:  {plugin.InternalCallHookGenTime.TotalMilliseconds:0}ms{(plugin.IsPrecompiled ? " [precompiled]" : string.Empty)}{(plugin.IsExtension ? " [ext]" : string.Empty)}");
			builder.AppendLine($"  Uptime:                 {TimeEx.Format(plugin.Uptime, true).ToLower()}");
			builder.AppendLine($"  Total Hook Time:        {plugin.TotalHookTime.TotalMilliseconds:0}ms");
			builder.AppendLine($"  Total Memory Used:      {ByteEx.Format(plugin.TotalMemoryUsed, shortName: true).ToLower()}");
			builder.AppendLine($"  Internal Hook Override: {plugin.InternalCallHookOverriden}");
			builder.AppendLine($"  Has Conditionals:       {plugin.HasConditionals}");
			builder.AppendLine($"  Mod Package:            {plugin.Package.Name} ({plugin.Package.PluginCount}){((plugin.Package.IsCoreMod) ? $" [core]" : string.Empty)}");
			builder.AppendLine($"  Processor:              {(plugin.Source == null ? "[standalone]" : $"{plugin.Source.Source.Name} [{plugin.Source.Source.Extension}]")}");

			if (plugin.CuiHandler is { } cuiHandler)
			{
				builder.AppendLine($"  Carbon CUI:             {cuiHandler.Pooled:n0} pooled, {cuiHandler.Used:n0} used");
			}

			var permissions = AccessControl.Current.GetRegistered(plugin);

			if (permissions.Length > 0)
			{
				builder.AppendLine($"  Permissions:            {permissions.ToString("\n                          ")}");
			}

			builder.AppendLine(string.Empty);

			if (count != 1)
			{
				builder.AppendLine(table.ToStringMinimal());
			}

			arg.ReplyWith(builder.ToString());
			Pool.FreeUnmanaged(ref builder);
		}
	}

	[ConsoleCommand("plugincmds", "Prints a full list of chat and console commands for a specific plugin.")]
	[AuthLevel(2)]
	private void PluginCmds(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs(1))
		{
			Logger.Warn("You must provide the name of a plugin to print plugin command information.");
			return;
		}

		var name = arg.GetString(0).ToLower();
		var plugin = ModLoader.Packages.SelectMany(x => x.Plugins).FirstOrDefault(x => x.Name.Equals(name, StringComparison.InvariantCultureIgnoreCase) || x.Name.Contains(name, CompareOptions.OrdinalIgnoreCase));

		if (plugin == null)
		{
			arg.ReplyWith("Couldn't find that plugin.");
			return;
		}

		var builder = Pool.Get<StringBuilder>();
		var count = 1;

		using (var table = new StringTable("chat commands"))
		{
			foreach (var command in Community.Runtime.CommandManager.Chat.Where(x => x.Reference == plugin).Distinct())
			{
				if (command.HasFlag(CommandFlags.Protected) || command.HasFlag(CommandFlags.Hidden))
				{
					continue;
				}

				table.AddRow(command.Name);

				count++;
			}

			builder.AppendLine(table.ToStringMinimal());
		}

		using (var table = new StringTable("console commands"))
		{
			count = 1;
			foreach (var command in Community.Runtime.CommandManager.ClientConsole.Where(x => x.Reference == plugin))
			{
				if (command.HasFlag(CommandFlags.Protected) || command.HasFlag(CommandFlags.Hidden))
				{
					continue;
				}

				table.AddRow(command.Name);

				count++;
			}

			builder.AppendLine(table.ToStringMinimal());
		}

		arg.ReplyWith(builder.ToString());
		Pool.FreeUnmanaged(ref builder);
	}

	[ConsoleCommand("reloadconfig", "Reloads a plugin's config file. This might have unexpected results, use cautiously.")]
	[AuthLevel(2)]
	private void ReloadConfig(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs(1))
		{
			Logger.Warn("You must provide the name of a plugin or use * to reload all plugin configs.");
			return;
		}

		ProcessableFilesLookup();

		var name = arg.GetString(0);
		switch (name)
		{
			case "*":
				{

					foreach (var package in ModLoader.Packages)
					{
						foreach (var plugin in package.Plugins)
						{
							plugin.ILoadConfig();
							plugin.Load();
							plugin.Puts($"Reloaded plugin's config.");
						}
					}

					break;
				}

			default:
				{
					var pluginFound = false;

					foreach (var mod in ModLoader.Packages)
					{
						var plugins = Facepunch.Pool.Get<List<Plugin>>();
						plugins.AddRange(mod.Plugins);

						foreach (var plugin in plugins)
						{
							if (plugin.Name.Equals(name, StringComparison.InvariantCultureIgnoreCase))
							{
								plugin.ILoadConfig();
								plugin.Load();
								plugin.Puts($"Reloaded plugin's config.");
								pluginFound = true;
							}
						}

						Facepunch.Pool.FreeUnmanaged(ref plugins);
					}

					if (!pluginFound)
					{
						Logger.Warn($"Plugin {name} was not found or was typed incorrectly.");
					}
					break;
				}
		}
	}

#if DEBUG
	[Conditional("DEBUG")]
	[ConsoleCommand("pluginintgen", "Generates the internal hook call override in 'carbon/plugins/debug'.")]
	[AuthLevel(2)]
	private void GenerateInternal(ConsoleSystem.Arg arg)
	{
		var plugin = ModLoader.FindPlugin(arg.GetString(0));

		if (plugin == null)
		{
			arg.ReplyWith($"Couldn't find plugin");
			return;
		}

		if (string.IsNullOrEmpty(plugin.InternalCallHookSource))
		{
			arg.ReplyWith($"No Internal CallHook override source for '{plugin.ToPrettyString()}'");
			return;
		}

		var path = Path.Combine(Defines.GetScriptDebugFolder(), $"{Path.GetFileNameWithoutExtension(plugin.FileName)}.Internal.cs");
		OsEx.File.Create(path, plugin.InternalCallHookSource);
		arg.ReplyWith($"Saved at '{path}'");
	}
#endif

	[ConsoleCommand("uninstallplugin", "Unloads and uninstalls (moves the file to the backup folder) the plugin with the name.")]
	[AuthLevel(2)]
	private void UninstallPlugin(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs(1))
		{
			Logger.Warn("You must provide the name of a plugin to uninstall it.");
			return;
		}

		ProcessableFilesLookup();

		var name = arg.GetString(0);
		switch (name)
		{
			default:
				{
					var path = FindPluginFile(name);
					var pluginFound = false;
					var pluginPrecompiled = false;

					foreach (var mod in ModLoader.Packages)
					{
						using var plugins = Pool.Get<PooledList<Plugin>>();
						plugins.AddRange(mod.Plugins);

						foreach (var plugin in plugins.Where(plugin => plugin.Name.Equals(name, StringComparison.InvariantCultureIgnoreCase)))
						{
							pluginFound = true;

							if (plugin.IsPrecompiled)
							{
								pluginPrecompiled = true;
							}
						}
					}

					if (!pluginFound)
					{
						if (string.IsNullOrEmpty(path.Path))
						{
							Logger.Warn($"Plugin {name} was not found or was typed incorrectly.");
						}
						else
						{
							Logger.Warn($"Plugin {name} was not loaded but was marked as ignored.");
						}
						return;
					}

					if (pluginPrecompiled)
					{
						Logger.Warn($"Plugin {path.Id} is a precompiled plugin which can only be unloaded/uninstalled programmatically.");
						return;
					}

					OsEx.File.Move(path.Path, Path.Combine(Defines.GetScriptBackupFolder(), Path.GetFileName(path.Path)));
					break;
				}
		}
	}

	[ConsoleCommand("installplugin", "Looks up the backups directory and moves the plugin back in the plugins folder installing it with the name.")]
	[AuthLevel(2)]
	private void InstallPlugin(ConsoleSystem.Arg arg)
	{
		if (!arg.HasArgs(1))
		{
			Logger.Warn("You must provide the name of a plugin to uninstall it.");
			return;
		}

		ProcessableFilesLookup();

		var name = arg.GetString(0);
		switch (name)
		{
			default:
				{
					var path = Path.Combine(Defines.GetScriptBackupFolder(), $"{name}.cs");

					if (!OsEx.File.Exists(path))
					{
						Logger.Warn($"Plugin {name} was not found or was typed incorrectly.");
						return;
					}

					OsEx.File.Move(path, Path.Combine(Defines.GetScriptsFolder(), Path.GetFileName(path)));
					break;
				}
		}
	}
}
