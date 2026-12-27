using Carbon.Events;
using Terminal;
#if FERRITE
using Application = Ferrite.Application;
#else
using Application = UnityEngine.Application;
#endif

namespace Carbon;

public partial class Community
{
	public static Community Runtime { get; set; }

	public Community()
	{
		try
		{
			Events.Subscribe(CarbonEvent.CarbonStartup, args =>
			{
				if (!Config.Logging.ReducedLogging)
				{
					Logger.Log($"Carbon fingerprint: {Analytics.ClientID}");
					Logger.Log($"System fingerprint: {Analytics.SystemID}");
				}
				Analytics.SessionStart();
			});

			Events.Subscribe(CarbonEvent.CarbonStartupComplete, args =>
			{
				Components.Analytics.on_server_startup();
			});

			var newlineSplit = new[] { '\n' };

			Application.logMessageReceived += (string condition, string stackTrace, LogType type) =>
			{
				switch (type)
				{
					case LogType.Error:
					case LogType.Exception:
					case LogType.Assert:
						if (!string.IsNullOrEmpty(condition) &&	(condition.StartsWith("Null") || condition.StartsWith("Index")))
						{
							var trace = stackTrace.Split(newlineSplit, StringSplitOptions.RemoveEmptyEntries);
							var resultTrace = string.Empty;

							for (int i = 0; i < trace.Length; i++)
							{
								var t = trace[i];
								if (string.IsNullOrEmpty(t)) continue;

								resultTrace += $"  at {t}\n";
							}

							Array.Clear(trace, 0, trace.Length);
							resultTrace = resultTrace.TrimEnd();
							Logger.Write(Carbon.Logging.Severity.Error, $"Unhandled error occurred ({condition})\n{resultTrace}", nativeLog: false);
#if WIN
							ServerConsole.Instance.HandleLog(resultTrace, null, type);
#else
							Console.WriteLine(resultTrace);
#endif
						}
						break;
				}
			};
		}
		catch (Exception ex)
		{
			Logger.Error("Critical error", ex);
		}
	}

	/// <summary>Fired once, right before the server counts as initialized.</summary>
	public event Action ServerInitializing;

	public void MarkServerInitialized(bool wants)
	{
		if (wants && !IsServerInitialized)
		{
			ServerInitializing?.Invoke();
		}

		IsServerInitialized = wants;
	}
	public void ClearCommands(bool all = false)
	{
		CommandManager.ClearCommands(command => all || command.Reference is Plugin plugin && !plugin.IsCorePlugin);
	}

	public void RefreshConsoleInfo()
	{
		if (!IsConfigReady || !Config.Misc.ShowConsoleInfo)
		{
			return;
		}
		if (ServerConsole.Instance == null || ServerConsole.Instance.input == null)
		{
			return;
		}
		if (ServerConsole.Instance.input.statusText.Length != 4)
		{
			ServerConsole.Instance.input.statusText = new string[4];
			ServerConsole.Instance.input.Initialize();
		}


		if (IsServerInitialized)
		{
			var version =
#if DEBUG
	Analytics.InformationalVersion;
#else
            Analytics.Version;
#endif

			ServerConsole.Instance.input.statusText[3] = $" Carbon" +
#if MINIMAL
			$" Minimal" +
#endif
	$" v{version}, {ModLoader.Packages.Count:n0} mods, {ModLoader.Packages.Sum(x => x.Plugins.Count):n0} plgs, {Modules.EnabledCount:n0}/{Modules.Count:n0} mdls, {AssemblyEx.Extensions.Loaded.Count:n0} exts, {StoredModifiers.Entities?.Count:n0} mdfs";
		}
		else
		{
			ServerConsole.Instance.input.statusText[3] = string.Empty;
		}
	}

}
