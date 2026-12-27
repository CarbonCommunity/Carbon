using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Carbon.Components;
using Newtonsoft.Json;

namespace Carbon.Managers;
#pragma warning disable IDE0051

/// <summary>
/// Anonymous usage analytics (version, platform, plugin counts), sent to Google Analytics. Opt out through config.json.
/// </summary>
public class AnalyticsManager : FacepunchBehaviour
{
	/// <summary>Anonymous, persistent server identifier stored in the server identity folder.</summary>
	public struct Identity
	{
		public string UID { get; set; }
	}

	/// <summary>What is left behind by a run, so the next one can tell whether it ended properly.</summary>
	private struct Run
	{
		public string Version { get; set; }
		public DateTime Started { get; set; }
		public DateTime LastSeen { get; set; }
	}

	private struct Event
	{
		public string Name;
		public Dictionary<string, object> Parameters;
	}

	/// <summary>Seconds between two signs of life, which is what counts a server as online.</summary>
	public const float EngagementInterval = 300f;

	/// <summary>Seconds events are gathered for before they are sent together.</summary>
	public const float FlushInterval = 10f;

	/// <summary>Seconds between two summaries of what happens too often to send one by one.</summary>
	public const float SummaryInterval = 3600f;

	private const int MaxEventsPerRequest = 25;
	private const int MaxQueuedEvents = 500;
	private const int MaxParameterLength = 100;
	private const int MaxSegmentLength = 36;

	private readonly ConcurrentQueue<Event> _queue = new();
	private int _sessions;
	private float _lastUpdate;
	private float _lastFlush;
	private float _lastSummary;
	private float _lastEngagement;
	private bool _hasStarted;
	private Run _run;
	private static string _location;

	private string MeasurementQuery;
	private const string MeasurementEntrypoint = "https://www.google-analytics.com/mp/collect";
	private const string MeasurementID = "G-RVGCEC6EXC";
	private const string MeasurementSecret = "-AJm3EOSQ4Wlq6cnBCBBgQ";

	/// <summary>Whether the server sends analytics. Safe to read from any thread.</summary>
	public bool Enabled
	{ get; private set; }

	public bool HasNewIdentifier
	{ get; private set; }

	public string Branch
	{ get => _branch.Value; }

	private static readonly Lazy<string> _branch = new(() =>
	{
		return _infoVersion.Value switch
		{
			string s when s.Contains("Debug") => "debug",
			string s when s.Contains("Release") => "release",
			string s when s.Contains("Minimal") => "minimal",
			_ => "Unknown"
		};
	});

	public string InformationalVersion
	{ get => _infoVersion.Value; }

	private static readonly Lazy<string> _infoVersion = new(() =>
	{
		return typeof(Community).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;
	});

	public string Platform
	{ get => _platform.Value; }

	/// <summary>Which package of Carbon this is.</summary>
	public string Edition =>
#if MINIMAL
		"minimal"
#elif VANILLA
		"vanilla"
#else
		"carbon"
#endif
#if FERRITE
		+ " ferrite"
#endif
		;

	public bool IsMinimalBuild =>
#if MINIMAL
		true;
#else
		false;
#endif

	private static readonly Lazy<string> _platform = new(() =>
	{
		return RuntimeInformation.IsOSPlatform(OSPlatform.Windows) switch
		{
			true => "windows",
			false => "linux"
		};
	});

	public string Protocol
	{ get => _protocol.Value; }

	private static readonly Lazy<string> _protocol = new(() =>
	{
		return typeof(Community).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>().Version;
	});

	public string UserAgent
	{ get => _userAgent.Value; }

	private static readonly Lazy<string> _userAgent = new(() =>
	{
		return $"carbon/{_version.Value} ({_platform.Value}; x64; {_branch.Value};"
			+ $" +https://github.com/CarbonCommunity/Carbon)";
	});

	public string Version
	{ get => _version.Value; }

	private static readonly Lazy<string> _version = new(() =>
	{
		return typeof(Community).Assembly.GetName().Version.ToString();
	});

	public string ClientID
	{ get => _serverInfo.Value.UID; }

	private static readonly Lazy<Identity> _serverInfo = new(() =>
	{
		Identity info = default;

		try
		{
			_location = Path.Combine(Defines.GetRustRootFolder(), "server", ConVar.Server.identity, "carbon.id");

			if (File.Exists(_location))
			{
				string raw = File.ReadAllText(_location);
				info = JsonConvert.DeserializeObject<Identity>(raw);
				if (!_serverInfo.Equals(default(Identity))) return info;
			}

			Services.Analytics.HasNewIdentifier = true;
			info = new Identity { UID = $"{Guid.NewGuid()}" };
			Logger.Warn($"A new server identity was generated.");
			File.WriteAllText(_location, JsonConvert.SerializeObject(info, Formatting.Indented));
		}
		catch (Exception e)
		{
			Logger.Error("Unable to process server identity", e);
		}

		return info;
	});

	public string SessionID
	{ get; private set; }

	public string SystemID
	{ get => Engine.SystemInfo.deviceUniqueIdentifier; }

	/// <summary>Describes the server, on everything it sends. Google calls these user properties.</summary>
	public ConcurrentDictionary<string, object> Segments { get; } = new();

	private static string RunLocation => Path.Combine(Defines.GetRustRootFolder(), "server", ConVar.Server.identity, "carbon.run");

	public void Awake()
	{
		HasNewIdentifier = false;
		_lastEngagement = float.MinValue;
		SessionID = Util.GetRandomNumber(10);

		BootConfig.Init();

		Enabled = enabled = BootConfig.Singleton.Analytics.Enabled;

		if (!Enabled)
		{
			Logger.Warn("You have opted out from analytics data collection");
		}
		else
		{
			Logger.Warn("We use Google Analytics to collect basic data about Carbon such as versions, platform, branch, plug-in count, and which plug-ins fail or are slow.");
			Logger.Warn("We have no access to any personal identifiable data such as steamids, server name, ip:port, title or description.");
			Logger.Warn("If you'd like to opt-out, disable it in the 'config.json' file.");
		}

		Segments["branch"] = Branch;
		Segments["platform"] = Platform;
		Segments["version"] = Version;
		Segments["edition"] = Edition;
		Segments["channel"] = Build.Git.Branch;
		Segments["rust"] = Rust.Protocol.printable;

		MeasurementQuery = $"{MeasurementEntrypoint}?api_secret={MeasurementSecret}&measurement_id={MeasurementID}";
	}

	private void Update()
	{
		var delta = Engine.Time.unscaledDeltaTime;
		_lastUpdate += delta;
		_lastFlush += delta;
		_lastSummary += delta;

		if (_lastUpdate >= EngagementInterval)
		{
			_lastUpdate = 0;
			SaveRun();
			LogEvent("user_engagement");
		}

		if (_lastSummary >= SummaryInterval)
		{
			_lastSummary = 0;
			Analytics.slow_hooks();
		}

		if (_lastFlush >= FlushInterval)
		{
			_lastFlush = 0;
			Flush();
		}
	}

	private void OnApplicationQuit()
	{
		SessionEnd();
	}

	/// <summary>Says that the server is up. Only the first call of a run counts, as Carbon can reload.</summary>
	public void SessionStart()
	{
		if (!Enabled || _hasStarted)
		{
			return;
		}

		_hasStarted = true;

		// Reading the ID is what finds out whether it is new
		_ = ClientID;

		ReportLastRun();
		LogEvent("user_engagement");
	}

	/// <summary>Sends what is left and notes that the server was shut down properly.</summary>
	public void SessionEnd()
	{
		if (!_hasStarted)
		{
			return;
		}

		_hasStarted = false;
		Analytics.slow_hooks();
		Flush();

		try
		{
			File.Delete(RunLocation);
		}
		catch (Exception) { }
	}

	private void ReportLastRun()
	{
		try
		{
			if (File.Exists(RunLocation))
			{
				var last = JsonConvert.DeserializeObject<Run>(File.ReadAllText(RunLocation));
				Analytics.unclean_shutdown(last.Version, last.LastSeen - last.Started);
			}
		}
		catch (Exception) { }

		_run = new Run { Version = Version, Started = DateTime.UtcNow };
		SaveRun();
	}

	private void SaveRun()
	{
		if (!_hasStarted)
		{
			return;
		}

		try
		{
			_run.LastSeen = DateTime.UtcNow;
			File.WriteAllText(RunLocation, JsonConvert.SerializeObject(_run));
		}
		catch (Exception) { }
	}

	public void LogEvent(string eventName)
		=> SendEvent(eventName);

	/// <summary>Queues an event. It is sent within seconds, together with others. Safe to call from any thread.</summary>
	public void LogEvents(string eventName, Dictionary<string, object> parameters = null)
	{
		if (!Enabled || _queue.Count >= MaxQueuedEvents)
		{
			return;
		}

		_queue.Enqueue(new Event { Name = eventName, Parameters = parameters });
	}

	/// <summary>Sends a sign of life. Google finds out the country and counts new servers and sessions from these.</summary>
	public void SendEvent(string eventName)
	{
		if (!Enabled)
		{
			return;
		}

		var delta = Math.Min(Math.Max(Engine.Time.realtimeSinceStartup - _lastEngagement, 0f), float.MaxValue);
		_lastEngagement = Engine.Time.realtimeSinceStartup;

		const string url = "https://www.google-analytics.com/g/collect";
		var query = new StringBuilder($"v=2&tid={MeasurementID}&cid={ClientID}&en={eventName}");

		if (delta >= 1800f)
		{
			if (delta == float.MaxValue)
			{
				delta = 0;
			}

			SessionID = Util.GetRandomNumber(10);
			query.Append("&_ss=1");
			_sessions++;
		}

		if (HasNewIdentifier)
		{
			HasNewIdentifier = false;
			query.Append("&_fv=1");
		}

		query.Append($"&seg=1&_et={Math.Round(delta * 1000f)}&sid={SessionID}&sct={_sessions}");

		foreach (var segment in Segments)
		{
			query.Append($"&up.{segment.Key}={Uri.EscapeDataString(Shorten(segment.Value?.ToString(), MaxSegmentLength))}");
		}

#if DEBUG_VERBOSE
		query.Append("&_dbg=1");
#endif

		SendRequest($"{url}?{query}&_z={Util.GetRandomNumber(10)}");
	}

	/// <summary>Sends everything that is queued.</summary>
	public void Flush()
	{
		while (!_queue.IsEmpty)
		{
			var events = new List<object>();

			while (events.Count < MaxEventsPerRequest && _queue.TryDequeue(out var entry))
			{
				var parameters = new Dictionary<string, object>
				{
					["session_id"] = SessionID,
					["engagement_time_msec"] = 1,
#if DEBUG_VERBOSE
					["debug_mode"] = 1,
#endif
				};

				if (entry.Parameters != null)
				{
					foreach (var parameter in entry.Parameters)
					{
						parameters[parameter.Key] = parameter.Value is string text ? Shorten(text, MaxParameterLength) : parameter.Value;
					}
				}

				events.Add(new { name = entry.Name, @params = parameters });
			}

			var segments = new Dictionary<string, object>();

			foreach (var segment in Segments)
			{
				segments[segment.Key] = new { value = Shorten(segment.Value?.ToString(), MaxSegmentLength) };
			}

			SendRequest(MeasurementQuery, JsonConvert.SerializeObject(new
			{
				client_id = ClientID,
				non_personalized_ads = true,
				user_properties = segments,
				events
			}));
		}
	}

	/// <summary>Google drops values that are longer than it allows.</summary>
	private static string Shorten(string text, int length)
	{
		return text == null || text.Length <= length ? text ?? string.Empty : text.Substring(0, length);
	}

	/// <summary>Every request has its own client, as one can't send a second request while the first is on its way.</summary>
	private void SendRequest(string url, string body = null)
	{
		try
		{
			var client = new WebClient { Encoding = Encoding.UTF8 };
			client.Headers.Add(HttpRequestHeader.UserAgent, UserAgent);
			client.Headers.Add(HttpRequestHeader.ContentType, "application/json");
			client.UploadStringCompleted += (_, _) => client.Dispose();
			client.UploadStringAsync(new Uri(url), "POST", body ?? string.Empty);
		}
		catch (Exception) { }
	}
}
