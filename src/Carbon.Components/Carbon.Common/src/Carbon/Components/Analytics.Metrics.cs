using System.Text.RegularExpressions;
using Facepunch;

namespace Carbon.Components;

public partial struct Analytics
{
	private struct SlowHook
	{
		public int Count;
		public int LagSpikes;
		public int Collections;
		public double TotalTime;
		public double MaxTime;
	}

	private const int MaxSlowHooks = 20;
	private const int MaxFailures = 200;

	private static readonly Dictionary<(string hook, string plugin, string version), SlowHook> _slowHooks = new();
	private static readonly HashSet<string> _failures = new();
	private static readonly Regex _identifiers = new(@"\w+://\S+|[\w.+-]+@[\w-]+\.[\w.]+|\b\d{1,3}(?:\.\d{1,3}){3}(?::\d+)?\b|\b\d{15,}\b", RegexOptions.Compiled);
	private static readonly Regex _folders = new(@"(?:[a-z]:)?[\\/](?:[^\\/:*?""<>|\r\n]+[\\/])+(?<name>[^\\/:*?""<>|\s']*)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	/// <summary>
	/// Metric executed whenever the server started up. Sends anonymous information about Carbon and Rust versions.
	/// </summary>
	public static void on_server_startup()
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Include("protocol", Community.Runtime.Analytics.Protocol).
			Include("commit", Build.Git.HashShort).
			Include("rust_changeset", BuildInfo.Current.Scm.ChangeId).
			Submit("on_server_startup");
	}

	/// <summary>
	/// Metric executed when the server is fully initialized. Sends anonymous information about overall plugin, extension, module and hook count and initial plugin hook memory and time usage.
	/// </summary>
	public static void on_server_initialized()
	{
		if (!Enabled)
		{
			return;
		}

		var plugins = ModLoader.Packages.Sum(x => x.Plugins.Count);

		Community.Runtime.Analytics.Segments["plugin_range"] = plugins switch
		{
			0 => "0",
			<= 10 => "1-10",
			<= 25 => "11-25",
			<= 50 => "26-50",
			<= 100 => "51-100",
			_ => "Over 100"
		};

		Singleton.
			Include("plugin_count", plugins).
			Include("plugin_memory_kb", Math.Round(ModLoader.Packages.Sum(x => x.Plugins.Sum(y => (double)y.TotalMemoryUsed)) / 1024)).
			Include("plugin_hook_ms", Math.Round(ModLoader.Packages.Sum(x => x.Plugins.Sum(y => y.TotalHookTime.TotalMilliseconds)))).
			Include("extension_count", Community.Runtime.AssemblyEx.Extensions.Loaded.Count).
			Include("module_count", Community.Runtime.AssemblyEx.Modules.Loaded.Count).
			Include("hook_count", Community.Runtime.HookManager.LoadedDynamicHooks.Count(x => x.IsInstalled) + Community.Runtime.HookManager.LoadedStaticHooks.Count(x => x.IsInstalled)).
			Include("startup_seconds", Math.Round(Engine.Time.realtimeSinceStartup)).
			Submit("on_server_initialized");
	}

	/// <summary>
	/// Metric executed when the server starts and the run before it was never shut down, so it crashed or was killed.
	/// </summary>
	public static void unclean_shutdown(string version, TimeSpan uptime)
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Include("last_version", version).
			Include("uptime_minutes", Math.Round(uptime.TotalMinutes)).
			Submit("unclean_shutdown");
	}

	/// <summary>
	/// Metric executed whenever a plugin constructor fails. Only says which kind of error it was, as its message is up to the plugin and could hold anything.
	/// </summary>
	public static void plugin_constructor_failure(Plugin plugin, Exception ex)
	{
		var exception = ex.InnerException ?? ex;
		PluginFailed("constructor", plugin.Name, plugin.Version.ToString(), exception.GetType().Name, null);
	}

	/// <summary>
	/// Metric executed whenever a plugin doesn't compile. Shows what an update of Rust or Carbon broke.
	/// </summary>
	public static void plugin_compile_failure(string file, string code, string error)
	{
		PluginFailed("compile", System.IO.Path.GetFileNameWithoutExtension(file), null, code, error);
	}

	/// <summary>Sends each failure once per run, as people compile the same mistake many times while they work on a plugin.</summary>
	private static void PluginFailed(string stage, string plugin, string version, string code, string error)
	{
		if (!Enabled)
		{
			return;
		}

		lock (_failures)
		{
			if (_failures.Count >= MaxFailures || !_failures.Add($"{stage} {plugin} {version} {code}"))
			{
				return;
			}
		}

		var metric = Singleton.
			Include("stage", stage).
			Include("plugin", plugin).
			Include("error_code", code).
			Include("count", 1);

		if (error != null)
		{
			metric = metric.Include("error", Anonymize(error));
		}

		if (version != null)
		{
			metric = metric.Include("plugin_version", version);
		}

		metric.Submit("plugin_failed");
	}

	/// <summary>Takes out what could tell who or where someone is: folders, web and email addresses, IPs and Steam IDs.</summary>
	public static string Anonymize(string text)
	{
		return string.IsNullOrEmpty(text) ? string.Empty : _folders.Replace(_identifiers.Replace(text, "*"), match => match.Groups["name"].Value.Contains('.') ? match.Groups["name"].Value : "*");
	}

	/// <summary>
	/// Metric executed when the plugins finished loading on startup, giving us anonymous statistics about the base plugin types used overall.
	/// </summary>
	public static void batch_plugin_types()
	{
		if (!Enabled)
		{
			return;
		}

		foreach (var group in ModLoader.Packages.SelectMany(package => package.Plugins).GroupBy(plugin => plugin.HookableType.BaseType?.Name))
		{
			if (!string.IsNullOrEmpty(group.Key))
			{
				Singleton.
					Include("plugin_type", group.Key).
					Include("count", group.Count()).
					Submit("batch_plugin_types");
			}
		}
	}

	/// <summary>
	/// Counts a major time warning caused by a plugin. They are sent together by <see cref="slow_hooks"/>.
	/// </summary>
	public static void plugin_time_warn(string readableHook, Plugin basePlugin, double afterHookTime, bool lagSpike, bool hasGcCollected)
	{
		if (!Enabled)
		{
			return;
		}

		var key = (readableHook, basePlugin.Name, basePlugin.Version.ToString());

		lock (_slowHooks)
		{
			_slowHooks.TryGetValue(key, out var slow);
			slow.Count++;
			slow.TotalTime += afterHookTime;
			slow.MaxTime = Math.Max(slow.MaxTime, afterHookTime);

			if (lagSpike)
			{
				slow.LagSpikes++;
			}

			if (hasGcCollected)
			{
				slow.Collections++;
			}

			_slowHooks[key] = slow;
		}
	}

	/// <summary>
	/// Metric executed every hour for each hook of a plugin that caused time warnings, starting with those that took the most time.
	/// </summary>
	public static void slow_hooks()
	{
		KeyValuePair<(string hook, string plugin, string version), SlowHook>[] hooks;

		lock (_slowHooks)
		{
			hooks = _slowHooks.OrderByDescending(x => x.Value.TotalTime).Take(MaxSlowHooks).ToArray();
			_slowHooks.Clear();
		}

		if (!Enabled)
		{
			return;
		}

		foreach (var slow in hooks)
		{
			Singleton.
				Include("hook", slow.Key.hook).
				Include("plugin", slow.Key.plugin).
				Include("plugin_version", slow.Key.version).
				Include("count", slow.Value.Count).
				Include("total_ms", Math.Round(slow.Value.TotalTime)).
				Include("max_ms", Math.Round(slow.Value.MaxTime)).
				Include("lag_spikes", slow.Value.LagSpikes).
				Include("gc_collections", slow.Value.Collections).
				Submit("slow_hook");
		}
	}

	/// <summary>
	/// Metric executed whenever a Carbon-specific error occurred in the compilation process.
	/// </summary>
	public static void plugin_native_compile_fail(SourceFile initialSource, Exception ex)
	{
		if (!Enabled || initialSource == null)
		{
			return;
		}

		Singleton.
			Include("plugin", System.IO.Path.GetFileNameWithoutExtension(initialSource.ContextFilePath)).
			Include("error_code", ex.GetType().Name).
			Include("error", Anonymize(ex.Message)).
			Include("error_place", Anonymize(ex.StackTrace?.TrimStart().Split('\n')[0].Trim())).
			Include("count", 1).
			Submit("plugin_native_compile_fail");
	}

	/// <summary>
	/// Metric executed whenever an administrator is met with the greet splash screen panel.
	/// </summary>
	public static void admin_module_greet_continue()
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Submit("admin_module_greet_continue");
	}

	/// <summary>
	/// Metric executed when the Carbon mono-profiler gets started.
	/// </summary>
	public static void profiler_started(MonoProfiler.ProfilerArgs args, bool timed)
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Include("args", args.ToString()).
			Include("timed", timed ? "yes" : "no").
			Submit("profiler_started");
	}

	/// <summary>
	/// Metric executed whenever the Carbon mono-profiler get stopped.
	/// </summary>
	public static void profiler_ended(MonoProfiler.ProfilerArgs args, double duration, bool timed)
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Include("args", args.ToString()).
			Include("timed", timed ? "yes" : "no").
			Include("duration_seconds", Math.Round(duration)).
			Submit("profiler_ended");
	}

	/// <summary>
	/// Metric executed whenever the Carbon mono-profiler timeline started.
	/// </summary>
	public static void profiler_tl_started(MonoProfiler.ProfilerArgs args)
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Include("args", args.ToString()).
			Submit("profiler_tl_started");
	}

	/// <summary>
	/// Metric executed whenever the Carbon mono-profiler timeline stopped.
	/// </summary>
	public static void profiler_tl_ended(MonoProfiler.ProfilerArgs args, double duration, MonoProfiler.TimelineRecording.StatusTypes status)
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Include("args", args.ToString()).
			Include("status", status.ToString()).
			Include("duration_seconds", Math.Round(duration)).
			Submit("profiler_tl_ended");
	}

	/// <summary>
	/// Metric executed when an admin logs into Codefling through the Admin module.
	/// </summary>
	public static void codefling_login()
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Submit("codefling_login");
	}

	/// <summary>
	/// Metric executed whenever the WebControlPanel Bridge-based server successfully gets connected.
	/// </summary>
	public static void webcontrolpanel_serverconnect()
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Submit("webcontrolpanel_serverconnect");
	}

	/// <summary>
	/// Metric executed whenever a client connects to the WebControlPanel Bridge-based server.
	/// </summary>
	public static void webcontrolpanel_clientconnect()
	{
		if (!Enabled)
		{
			return;
		}

		Singleton.
			Submit("webcontrolpanel_clientconnect");
	}
}
