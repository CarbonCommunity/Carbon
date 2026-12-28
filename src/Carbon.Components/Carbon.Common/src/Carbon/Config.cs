using Carbon.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Command = Carbon.Commands.Command;

namespace Carbon.Core;

[Serializable]
public class Config
{
	/// <summary>Writes the Rust assemblies Carbon patched to carbon/developer, for people who build plugins and extensions. Assemblies are written on the next start.</summary>
	public bool DeveloperMode = false;
	/// <summary>Lists the server as modded. Off, it can still be listed as modded because of a module or Carbon Auto setting.</summary>
	public bool IsModded = true;
	/// <summary>What a chat message starts with to count as a command.</summary>
	public List<Command.Prefix> Prefixes = new();
	/// <summary>Short names for console commands. The key is what you type, the value is the command that runs.</summary>
	public Dictionary<string, string> Aliases;
	/// <summary>Lets Rust's RCON start. Off keeps it from starting, whatever the server's RCON settings are.</summary>
	public bool Rcon = true;
	/// <summary>IP address of this machine that web requests of plugins and image downloads go out from. Empty lets the system choose.</summary>
	public string WebRequestIp;

	/// <summary>Loading and reloading plugins when their files change.</summary>
	public WatchersConfig Watchers = new();
	/// <summary>Anonymous usage statistics.</summary>
	public AnalyticsConfig Analytics = new();
	/// <summary>Updating Carbon when the server starts.</summary>
	public SelfUpdatingConfig SelfUpdating = new();
	/// <summary>Measuring hooks and debugging plugins.</summary>
	public DebuggingConfig Debugging = new();
	/// <summary>How often plugin files are checked for changes.</summary>
	public ProcessorsConfig Processors = new();
	/// <summary>Which private parts of Rust plugins can use.</summary>
	public PublicizerConfig Publicizer = new();
	/// <summary>What Carbon writes to the console and its log files.</summary>
	public LoggingConfig Logging = new();
	/// <summary>Warnings of the profiler.</summary>
	public ProfilerConfig Profiler = new();
	/// <summary>How plugins are compiled.</summary>
	public CompilerConfig Compiler = new();
	/// <summary>Everything else.</summary>
	public MiscConfig Misc = new();

	/// <summary>Sections owned by packages, kept as they are.</summary>
	[JsonExtensionData]
	public Dictionary<string, JToken> Extensions = new();

	internal readonly string[] _invalidAliases =
	[
		"c.",
		"carbon."
	];

	public bool IsValidAlias(string input, out string reason)
	{
		reason = default;

		if (input.Contains(" "))
		{
			return false;
		}

		foreach (var alias in _invalidAliases)
		{
			if (!input.StartsWith(alias, StringComparison.OrdinalIgnoreCase)) continue;
			reason = alias;
			return false;
		}

		return true;
	}

	public class SelfUpdatingConfig
	{
		/// <summary>Installs the newest version of your Carbon build when the server starts.</summary>
		public bool Enabled = true;
		/// <summary>Downloads the newest hooks when the server starts. Off uses the ones already on disk.</summary>
		public bool HookUpdates = true;
		/// <summary>URL of an archive to install on every start in place of the published build. Needs Enabled.</summary>
		public string RedirectUri;
	}

	public class CompilerConfig
	{
		/// <summary>Keeps plugins compiling that still call methods Rust has replaced.</summary>
		public bool EnableProxy = true;
		/// <summary>Keeps compiled plugins in carbon/cache/compiler, so a restart only compiles the ones that changed. Off deletes them.</summary>
		public bool CacheCompiledPlugins = true;
		/// <summary>Compiles plugins but doesn't load them. Errors are still printed.</summary>
		public bool CompileTestMode = false;
		/// <summary>Unloads the running version of a plugin when its changed file doesn't compile. Off keeps the old version running.</summary>
		public bool UnloadOnFailure = false;
		/// <summary>Saves the code Carbon generated for a plugin that doesn't compile to carbon/plugins/debug. Debug builds only.</summary>
		public bool GenerateInternalCallHookSourceOnFailure = true;
		/// <summary>Symbols plugins can test with #if. CARBON and RUST are always added.</summary>
		public List<string> ConditionalCompilationSymbols;
	}

	public class ProfilerConfig
	{
		/// <summary>Reminds you every 5 minutes that a profile without a set duration is still recording.</summary>
		public bool RecordingWarnings = true;
	}

	public class WatchersConfig
	{
		/// <summary>Loads, reloads and unloads .cs plugins when their files change. Off, you do it with c.load, c.reload and c.unload.</summary>
		public bool ScriptWatchers = true;
		/// <summary>Loads, reloads and unloads .cszip plugins when their files change.</summary>
		public bool ZipScriptWatchers = true;
		/// <summary>Where plugins are looked for: 0 in carbon/plugins only, 1 in its subfolders too.</summary>
		public SearchOption ScriptWatcherOption = SearchOption.TopDirectoryOnly;
	}

	public class ProcessorsConfig
	{
		/// <summary>Seconds between checks for changed .cs plugins.</summary>
		public float ScriptProcessingRate = 0.2f;
		/// <summary>Seconds between checks for changed .cszip plugins.</summary>
		public float ZipScriptProcessingRate = 0.5f;
	}

	public class DebuggingConfig
	{
		/// <summary>Folder a debugger should look for the plugin files in. Debug builds only, with a debugger attached.</summary>
		public string ScriptDebuggingOrigin = string.Empty;
		/// <summary>Milliseconds a hook of a plugin has to take to count as a lag spike.</summary>
		public int HookLagSpikeThreshold = 1000;
		/// <summary>Estimates how much memory each hook call uses.</summary>
		public bool TrackHookMemory = true;
		/// <summary>Measures the memory of hook calls exactly with the profiler. Slower, and needs TrackHookMemory.</summary>
		public bool PreciseHookMemory = false;
	}

	public class LoggingConfig
	{
		/// <summary>Size in megabytes at which a new log file is started.</summary>
		public double LogSplitSize = 2.5;
		/// <summary>What gets logged: 0 errors only, 1 also warnings, 2 or higher also normal messages. Debug messages follow LogVerbosity.</summary>
		public Severity LogSeverity = Severity.Notice;
		/// <summary>When log files are written: 0 never, 1 every 5 seconds, 2 at once.</summary>
		public int LogFileMode = 2;
		/// <summary>How much debug output to log. Higher is more, -1 is none.</summary>
		public int LogVerbosity = 0;
		/// <summary>Meant to suggest a command when you mistype one in the console. It has no effect in 3.0. Chat suggestions are set by the prefix.</summary>
		public bool CommandSuggestions = true;
		/// <summary>Leaves out routine messages, mostly while the server starts.</summary>
		public bool ReducedLogging = true;
	}

	public class AnalyticsConfig
	{
		/// <summary>Sends anonymous numbers like the Carbon version, operating system and plugin count to the Carbon team, and which plugins fail or are slow.</summary>
		public bool Enabled = true;
	}

	public class PublicizerConfig
	{
		/// <summary>Rust assemblies whose private members plugins can use. The ones Carbon needs are added back when the config loads.</summary>
		public List<string> PublicizedAssemblies;
		/// <summary>Names that stay private, as regular expressions.</summary>
		public List<string> PublicizerMemberIgnores;
	}

	public class MiscConfig
	{
		/// <summary>Shows Carbon's status line at the bottom of the server console. Windows only.</summary>
		public bool ShowConsoleInfo = true;
		/// <summary>Players with auth level 2 or higher skip the cooldowns of commands.</summary>
		public bool BypassAdminCooldowns = false;
	}
}
