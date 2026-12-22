namespace Carbon.Events;

/// <summary>
/// Every event fired on the Carbon event bus.
/// </summary>
public enum CarbonEvent
{
	// Startup events
	StartupShared, StartupSharedComplete,
	FileSystemWarmup, FileSystemWarmupComplete,

	// Carbon related
	CarbonStartup, CarbonStartupComplete, CarbonShutdown, CarbonShutdownComplete, CarbonShutdownFailed,

	// Hook related
	HooksInstalled, HookValidatorRefreshed, HookFetchStart, HookFetchEnd, HooksPatchedFullFrame,

	// Component related
	ComponentLoaded, ComponentUnloaded, ComponentLoadFailed, ComponentUnloadFailed,

	// Extension related
	ExtensionLoaded, ExtensionUnloaded, ExtensionLoadFailed, ExtensionUnloadFailed,

	// Harmony related
	HarmonyLoaded, HarmonyLoadFailed,

	// Module related
	ModuleLoaded, ModuleUnloaded, ModuleLoadFailed, ModuleUnloadFailed,

	// Plugin related
	AllPluginsLoaded, AllPluginsInitialized, PluginPreload, PluginLoaded, PluginUnloaded,

	// Things that look like hooks
	OnServerInitialized, OnServerSave,

	// Library related (Permission, DataFileSystem are ready)
	LibrariesInstalled,

	// Plugin related. At the end so the values above stay the same for extensions that are already compiled
	PluginLoadFailed
}
