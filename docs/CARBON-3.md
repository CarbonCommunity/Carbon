# Carbon 3.0

Carbon 3.0 is a restructure of the whole project. The headline changes:

- **Two flavors.** *Carbon* (the default) ships the Oxide compatibility package and behaves like Carbon 2.x did. *Carbon Vanilla* is the standalone framework with no Oxide code in it.
- **A barebones core.** `VanillaPlugin` has hooks, commands and CUI. Everything Oxide (permissions, lang, timers, web requests, configs, data files) lives in the Oxide package. `CarbonPlugin` derives from `RustPlugin` and has all of it.
- **No more processors.** The script/zip/dev-folder processors, `CarbonProcessor` and `ModuleProcessor` were replaced by `PluginSources`, `Scheduler` and `ModuleRegistry`.
- **No more `API.*` namespace.** Contracts live in `Carbon.*` namespaces, and single-implementation interfaces became concrete, public classes.
- **Extension points everywhere.** Everything Oxide-related plugs in through public hooks, so anyone can build their own packages the same way.

## Layout

| Assembly | Role |
| --- | --- |
| `Carbon.SDK` | Low-level shared types: `CarbonEvent`, `Command`, hook attributes, addon contracts, `VersionNumber`, package attributes. |
| `Carbon.Common` | Everything else: plugin API (`Carbon.Plugins`), plugin sources + compiler (`Carbon.Core`), hooks (`Carbon.Hooks`), managers (`Carbon.Managers`), modules, CUI (`Carbon.Components`). |
| `Carbon.Bootstrap` | Boots the core `Services`, loads packages, then `Carbon.dll`. |
| `Carbon` | The boot component (`Initializer`) creating `Community.Runtime`. |
| `Carbon.Compat` | HarmonyMod conversion. |
| `Carbon.Oxide` | The Oxide compatibility package (left out of Carbon Vanilla). |
| `Carbon.Map` | What maps made for Carbon can do (`WorldExtras`, `MapZones`), a package shipped in both flavors. |
| `Carbon.WebPanel` | The web control panel, a package shipped in both flavors. |
| `Carbon.Hooks.Base` / `.Community` | Carbon's own hooks, shipped in both flavors. |
| `Carbon.Hooks.Oxide` | Generated Oxide hooks (left out of Carbon Vanilla). |

### Runtime systems

- `Services` (static, created at early boot): `Events`, `Commands`, `FileWatcher`, `Analytics`, `Downloads`, `Assemblies`.
- `Community.Runtime`: `PluginSources`, `HookManager` (`PatchManager`), `Scheduler`, `Modules` (`ModuleRegistry`), `Core`, `Config`. The manager properties (`Events`, `CommandManager`, …) forward to `Services`.

## Extension points

Packages are assemblies in `carbon/managed/packages`. They implement `ICarbonComponent`, load before `Carbon.dll`, and the plugin compiler references them automatically. Everything the Oxide package does goes through the hooks below:

| Hook | Purpose |
| --- | --- |
| `ModLoader.PluginBaseTypes` / `PluginNamespaces` | Accept more plugin base classes / namespaces. |
| `ScriptCompilationThread.SourceTransformers` / `ConditionalSymbols` | Rewrite plugin sources before compiling, add preprocessor symbols. |
| `PluginSources.Register(PluginSource)` | Load plugins from new formats or locations. |
| `AssemblyManager.Converters` | Rewrite third-party assemblies before they load (`AssemblyConverter`). |
| `PatchManager.HookAssemblies`, `Hooks.Updater.RemoteFiles` | Ship more hook assemblies. |
| `CommandLibrary.CallerFactories` | Bind custom caller types in command methods. |
| `LibraryLoader.Blacklist` | Keep assemblies from resolving. |
| `HarmonyConverter.AdditionalPatches`, `HarmonyPatchProcessor.PatchWhitelist.string_blacklist` | Extend HarmonyMod conversion. |
| `AccessControl.Current`, `CommandRuleAttribute` | Plug in a permission system. |
| `Localisation.Translator` | Translate Carbon's own phrases. |
| `CarbonEvent.LibrariesInstalled`, `Community.ServerInitializing`, `Scheduler.OnLateUpdate` | Set up and tick libraries. |
| `CorePlugin.PlayerConnecting` / `PlayerLanguageChanged` / `ChatRecorded` / `ShuttingDown`, `PlayerEx.Renamed` | React to players, chat and shutdown before plugins do. |
| `Config.Extensions` | Keep your own sections in `carbon/config.json`. |
| `ModLoader.DefaultPluginBaseType` | Base class of plugins made by `c.createplugin`. |
| `Community.InstallLibraries` / `InstallRuntime` (virtual) | Swap core implementations. |
| `VanillaPlugin.CreateCommandLibrary` (virtual) | Per-plugin command library. |
| `[assembly: StartupTask]`, `[assembly: InjectField]` | Declare file tasks / Rust fields that `Carbon.Startup` applies before Rust loads. |
| `AdminModule.ExtraTabs`, `PlayersTab.PlayerOptions`, `CarbonTab.ConfigurationOptions`, `PluginsTab.ExternalVendorFactory` / `LangEditorFactory`, `ImageDatabaseModule.DefaultImages` | Admin panel integrations. |
| `WebControlPanel.RpcTypes` | Web control panel calls (in `Carbon.WebPanel`). |

## Plugin bases

| Base | Where | What it has |
| --- | --- | --- |
| `Carbon.Plugins.Plugin` | `Carbon.Common` | Hooks, logging, Carbon CUI (`CuiHandler`, `CreateCUI`). |
| `VanillaPlugin` : `Plugin` | `Carbon.Common` | Adds `cmd` and the command attributes. No Oxide. |
| `Oxide.Core.Plugins.Plugin` : `Carbon.Plugins.Plugin` | `Carbon.Oxide` | Adds `permission`, `lang`, `timer`, `webrequest`, `cmd`, `Config`. |
| `RustPlugin` : `CSharpPlugin` : `CSPlugin` | `Carbon.Oxide` | Adds `rust`, `server`, `player`, chat and console printing. |
| `CarbonPlugin` : `RustPlugin` | `Carbon.Oxide` | Carbon's default base, fully Oxide-compatible. |

Carbon itself has no permissions, lang, timers, web requests, plugin configs or data files. Those are Oxide's, and Carbon Vanilla leaves them to developers. What Carbon's own features need is minimal and replaceable:

- `AccessControl.Current` decides who can use modules and the admin panel. Server owners only by default.
- `Localisation.Translator` translates Carbon's built-in phrases. English text from the code by default.
- `Community.Runtime.Scheduler` has `NextFrame`, `In` and `Every`.

## How Oxide compatibility works

The Oxide package (`Carbon.Oxide`) contains the real Oxide API under its real names: `Interface`, `OxideMod`, the plugin bases, `Permission`, `Lang`, `Timer`, `WebRequests`, `Command`, `DynamicConfigFile`, `DataFileSystem`, covalence, extensions, MySql/SQLite, and so on. It also owns the permission and lang commands, the admin panel tabs for them, and the `Permissions` and `Language` sections of `carbon/config.json`.

The CUI types are the exception. Carbon's CUI (`Carbon.Components`) is the base, and the types in `Oxide.Game.Rust.Cui` derive from it.

`OxideTypeMap` lists the names that need help resolving: the CUI types map to Carbon's, and names that exist in both worlds (`Plugin`, `VersionNumber`, `AutoPatchAttribute`) are pinned to Oxide's. `OxideSourceTranslator` applies it to plugin sources, the Oxide extension converter to precompiled extensions.

`OxideCore` (a core plugin inside the package) re-emits Carbon's `OnPlayer*` hooks as Oxide's covalence `OnUser*` hooks.

## Migrating

### Plugin developers (Carbon Vanilla)

- Derive from `VanillaPlugin` in `namespace Carbon.Plugins`.
- Remove every `using Oxide.*;`. The CUI types and `CuiHelper` are in `Carbon.Components`.
- Bring your own permissions, localization, config and data storage. Assign your own `AccessControl.Current` to have modules and `[Access("name")]` commands use your permission system, or derive from `CommandRuleAttribute` for your own command attributes.
- Replace Oxide APIs:

| Oxide API | Carbon replacement |
| --- | --- |
| `timer.Once` / `timer.Every` | `Community.Runtime.Scheduler.In` / `Every` |
| `Interface.CallHook` | `HookCaller.CallStaticHook(HookStringPool.GetOrAdd(name), …)` |
| `server.Command` | `ConsoleSystem.Run(ConsoleSystem.Option.Server, …)` |
| `plugins.Find` | `ModLoader.FindPlugin` |
| `IPlayer` / covalence | `BasePlayer`, plus `PlayerEx` helpers (`Rename`, `Ban`) |

- Only the base hooks (plugin lifecycle, server init/save/shutdown) and Carbon's Base + Community hooks exist. For anything else, use `[AutoPatch]` Harmony patches on nested classes.
- Precompiled plugins/extensions must be rebuilt against 3.0: namespaces and types moved.

### Plugin developers (Carbon)

Nothing to do for regular Oxide plugins. `CarbonPlugin` derives from `RustPlugin`, so both kinds have the same members. Code that went through Carbon's core plugin for them (`Community.Runtime.Core.timer`, `.permission`, …) should use its own members or `Interface.Oxide`.

### Server owners

- Pick the archive flavor: `Carbon.<OS>.<Config>.zip` (runs Oxide plugins), or `Carbon.<OS>.<Config>.Vanilla.zip` for Carbon plugins only. Self-updating stays on the installed flavor.
- Permission data moves from `oxide.users/groups.data` to `carbon.users/groups.data`. Carbon imports the old files once on first start, and leaves them in place.
- Admin panel: the uMod plugin browser doesn't exist in Carbon Vanilla. Its toggle is now "Disable external vendor".
- Carbon Vanilla doesn't clean up a previous Oxide install. Verify your game files if you're coming from Oxide, or use the default flavor, which does.

### Contributors

- `Community` is a single class (`CommunityInternal` is gone). `Carbon.dll` only contains `Initializer`.
- `BaseProcessor`/`IScriptProcessor`/… are gone. Use `Community.Runtime.PluginSources` (`Find`, `Prepare`, `Retry`, `LoadAll`, per-source `Entries`/`IgnoreList`).
- `Community.Runtime.ModuleProcessor.Modules` → `Community.Runtime.Modules.All`. `CarbonProcessor` next-frame queue → `Community.Runtime.Scheduler.NextFrame`.
- `API.Events`/`API.Commands`/`API.Hooks`/`API.Logger` → `Carbon.Events`/`Carbon.Commands`/`Carbon.Hooks`/`Carbon.Logging`. Addon contracts (`ICarbonComponent`, …) are in `Carbon`.
- Community hooks are built from source with every build. The CDN copies were compiled against 2.x.

## Known follow-ups

- `Carbon.Hooks.Oxide.dll` needs to be regenerated with the 3.0 generator (HOOKGEN pipeline). The CDN copy targets 2.x (`API.Hooks.Patch`) and won't load.
- The hook self-updater uses the same CDN layout as 2.x (`cdn.carbonmod.gg/hooks/server/<target>/<protocol>/...`). 3.0 builds must use their own protocol so they never pick up hooks built for 2.x.
- The docs site's "Oxide compatible" hook badge came from `MetadataAttribute.OxideCompatible`, which was removed from the SDK.
