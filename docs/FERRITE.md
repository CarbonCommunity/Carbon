# Carbon for Ferrite

Ferrite is Rust's .NET 11 server (no Mono, no `UnityEngine` assemblies). Carbon builds for it as a flavor alongside the
Unity one: `-p:CarbonFerrite=true` targets `net11.0` for any CPU, defines `FERRITE` and references
`rust/<windows|linux>_ferrite/bin`.

## Building

- `update` (`tools/build/{win,linux}`, also part of `setup`) downloads and publicizes Rust's Unity assemblies and those of
  the matching Ferrite branch, the latter into `rust/windows_ferrite` and `rust/linux_ferrite`. The branches follow the git branch (see
  [Releases](#releases)), or `main`'s when it has none. `update_staging` gets `staging` and `new-engine-staging`.
  Pass a Ferrite branch (`update new-engine`) to only get that one, or `-unity` to leave Ferrite out.
- `tools/build/win/test_server.bat -ferrite` (the `Test Server (Ferrite, …)` launch profiles on `Carbon.Ferrite`) builds
  Carbon for Ferrite, deploys it into a server under `.tmp/servers/<branch>` and starts it with `RustDedicated`.
- `build_debug`, `build_release` and `build_minimal` (also `_noarchive`) build Carbon, Carbon Vanilla and Carbon for Ferrite, the last one only
  when the Rust files have the preloader. `build.bat Debug auto auto -ferrite` only builds Ferrite.
- Ferrite builds through `src/Carbon.Ferrite.slnf` into
  `release/.tmp/<Config>.Ferrite` and archives as `Carbon.<OS>.<Config>.Ferrite`. `-vanilla` combines.
- Shared code uses `Engine.X` for a qualified engine type (`UnityEngine` or `Ferrite`, `src/.msbuild/EngineGlobalUsings.cs`)
  and `#if FERRITE` where the runtimes differ.

## Releases

Carbon for Ferrite is published in its own release, next to the Unity one. Both come from the same workflow run, commit and
version, and their notes link to each other. The Ferrite branch follows the Rust branch the Unity build uses
(`common-build.yml`); Rust's `aux` branches have no counterpart and skip Ferrite.

| Carbon branch | Rust branch | Unity release | Ferrite branch | Ferrite release |
| --- | --- | --- | --- | --- |
| `staging` | `staging` | `staging_build` | `new-engine-staging` | `staging_ferrite_build` |
| `release` | `release` | `release_build` | `new-engine-release` | `release_ferrite_build` |
| `production` | `release` | `production_build` | `new-engine-release` | `production_ferrite_build` |
| `main` | `release` | `edge_build` | `new-engine-release` | `edge_ferrite_build` |
| `experimental` | selected | `experimental_build` | follows the Rust branch | `experimental_ferrite_build` |

`production` is built from `release` right before Rust moves it to `public`, whose Ferrite branch is `new-engine`.

- Carbon starts from Ferrite's preloader (`Ferrite.Mods.Preload.dll`). While a Ferrite branch ships without it, `common-build.yml`
  and `hook-build.yml` skip Ferrite with a warning; they check on every run, so it's built again once the branch has it.
- Ferrite builds self-update from their own tag, looked up on `https://api.carbonmod.gg/releases`,
  or in the GitHub release's `.info` file when the API is unreachable or doesn't list the tag.
- `hook-build.yml` picks the Ferrite branch the same way. One run builds Unity's and Ferrite's hooks from the same
  `.opj` file, under the same protocol.

## Install and boot

The archive holds `carbon/` and `preload/Carbon.Ferrite.dll`. Extract it into the server's root and start the server with
`RustDedicated` as usual. Linux archives also have a `carbon.sh`, for the panels and containers that start Carbon with it: it only
runs `RustDedicated` with the same arguments. `carbon/tools/environment.sh` is there for the ones that source it (LinuxGSM) and does nothing. Carbon never writes to the server's own files (it only removes Carbon for Unity's, see below): only to `carbon/` and its `preload/Carbon.Ferrite.dll`, and Ferrite keeps what it patches in
`local/`.

Ferrite calls each [preloader](https://github.com/Facepunch/Ferrite/blob/master/docs/mods/preload.md) in `preload/` first
thing in `Main`, before any of Rust's assemblies load: Ferrite's equivalent of Doorstop on Unity.

1. `preload/Carbon.Ferrite.dll` (`[assembly: Ferrite.Mods.Preloader]`) installs a resolver for `carbon/managed` and calls
   `Doorstop.Entrypoint.Start` in `Carbon.Preloader`, which self-updates and starts `Carbon.Startup`, as on Unity. It's kept
   small. The self-updater replaces `carbon/managed`, `carbon/native` and this file. Files in use are renamed to
   `*.update-old` and removed on the next start.
2. `Carbon.Startup` (`FerritePreload`) runs the file tasks and registers its patches with `PreloadContext.PatchAssembly`:
   the publicizer, the `Bootstrap.Init_Tier0` → `Carbon.Bootstrap.Initialize` call, package fields and modifiers for the
   assemblies in `PublicizedAssemblies`, and the raised overrides for the assemblies that override a publicized member.
   The cache key covers what Ferrite can't see: `Carbon.Startup`, `Carbon.Bootstrap`, the publicizer config, package
   fields and modifiers.
3. Ferrite applies the patches, keeps the results in `local/preload/patched/<name>.<key>.dll` (reused while nothing
   changed) and loads them. Carbon starts from the patched `Bootstrap.Init_Tier0`, on the first launch.

`Defines.GetRustAssemblyFile` and `GetRustPatchedFile` give plugin compilation and the extension and module resolvers
Ferrite's patched copies before `bin`.

- `-carbon.disable` (or Ferrite's `--no-preload`) starts the server without Carbon.
- If Carbon fails while preloading, the server stops with exit code 70 rather than run half-patched.
- To remove Carbon, delete `carbon/` and `preload/Carbon.Ferrite.dll`. You don't need to verify the game files.
- A server that moves from Unity only needs Rust's Ferrite branch and this archive extracted over it. The first start removes what
  Carbon for Unity left (`UnityInstall`): Doorstop (`winhttp.dll` and `doorstop_config.ini`, or `libdoorstop.so`), `CarbonNative` and
  the libraries in `carbon/managed/lib` that only Unity's build ships. Libraries the owner added stay. A library that Ferrite's build
  starts shipping has to be taken off the list in `UnityInstall`.
- An update archive without `preload/Carbon.Ferrite.dll` (a `SelfUpdating.RedirectUri` still pointing to a Unity build) is skipped.
- Installs from older Carbons are cleaned up on the first start: the in-place install is restored from
  `carbon/ferrite/original`, and `HarmonyMods/Carbon.Ferrite.dll`, `RustCarbonDedicated(.exe)` and `carbon/ferrite` are
  removed.

## Plugins and extensions

- Plugin sources go through Ferrite's `ModFix.FixSource` and compile against `bin/` and .NET's runtime folder with the
  server's preprocessor symbols. Files importing `UnityEngine` also import `Ferrite`.
- Each plugin loads into its own collectible `AssemblyLoadContext`, unloaded once a recompile supersedes it.
- Extensions, modules and hook assemblies built for Unity go through `ModFix.FixAssembly` and load once each into the
  default context; a changed extension needs a restart.
- Plugin libraries (`//Reference: X`) go in `carbon/managed/lib`. A library built for Unity is adapted with
  `ModFix.FixAssembly` once, and plugins compile against the same adapted bytes that run. In the server's `bin/`, anything
  that loads a library before Carbon gets it unadapted.
- Lifecycle dispatch uses generated `ScriptType` tables when a table is fully safe; otherwise a type falls back to
  reflection with a `FER3001` or `FER3002` warning. See [FERRITE-LIFECYCLE-GENERATOR.md](./FERRITE-LIFECYCLE-GENERATOR.md).

## Profiler

CarbonNative profiles through Mono's profiler API, which .NET hasn't got. `MonoProfiler` keeps its API and data on
Ferrite with a managed backend (`src/Carbon.Profiler/src/MonoProfiler/Ferrite`):

- Calls, timings, exceptions and per-call allocations: a tracked plugin, module or extension gets probes woven into each
  method (Cecil, `FerriteInstrumenter`) before it loads. They read a flag while nothing records; while recording, each
  thread keeps its call stack as CarbonNative does, with the thread's allocation counter for allocations. Timings are
  taken on the main thread only, as on Mono.
- Allocations by type: an in-process EventPipe session (`EventListener`, the runtime's `AllocationSampled` event)
  samples about one allocation every 100 KB; counts and sizes are upscaled estimates.
- GC: collections and pause time from the GC's own counters.

As on Mono, tracking applies from the next load: `c.profile.plugin` and the admin panel recompile the plugin. Assemblies
on disk (`Assembly-CSharp` and the like) load before Carbon, so only Ferrite's own profiler covers them (below). Profiler
charts are drawn by a managed canvas (`Graphics.Canvas.cs`) on every platform.

### Ferrite's method profiler

Ferrite ships a native profiler that times every call of the methods a filter picks, in Rust, the engine, Carbon, libraries
and plugins, on every thread. `FerriteProfiler` drives it. The server has to start with its library loaded:

```
DOTNET_ENABLE_PROFILING=1
DOTNET_PROFILER={D124E018-95AD-41AD-ADB7-C44B24B6A666}
DOTNET_PROFILER_PATH=<server>\bin\win-x64\ferrite_method_profiler.dll
```

On Linux the path is the library in `bin/linux-x64`. `test_server.bat -ferrite -profile` does this.

| Command | |
|---|---|
| `c.profile.capture [plugins\|carbon\|all\|<filter>] [frames=30]` | Records, exports to `carbon/profiles/ferrite-*.json.gz`, logs a summary and fills the admin panel's profiler tab |
| `c.profile.instrument [scope]` | Prepares the methods only, so later captures don't contain their compilation |
| `c.profile.revert` | Takes the profiler off every method; happens by itself after a capture, or 15 minutes after instrumenting |
| `c.profile.capturestatus` | State |

- **Viewer:** the [profiler page](https://carbonmod.gg/tools/profiler-panel/) shows what each frame was made of, on the main thread.
  [Perfetto](https://ui.perfetto.dev) shows every thread.
- **Scopes:** `carbon` (default) is Carbon, plugins, extensions, modules, hooks and libraries. `all` adds Rust and the engine
  with Ferrite's default filter. A filter is globs over `Assembly!Namespace.Type::Method` separated by `;`, `!` excludes.
  Plugins are in assemblies named `Script.<file>.<guid>`.
- **Plugins stay in memory:** the profiler can't time collectible assemblies, so while its library is loaded plugins load
  into contexts that never unload. Each reload keeps the old copy until a restart: don't leave it on for good.
- **Left out:** methods the JIT inlines (their time is their caller's), assemblies built without optimisations (Carbon's
  Debug builds) and plugins loaded after `c.profile.instrument`.
- **Allocations** are recorded by default, which slows every allocation from startup on, captures or not.
  `FERRITE_METHOD_PROFILER_ALLOCATIONS=0` turns it off.
- **On a populated server** take short captures of `plugins` or `carbon`. Under `c.stress.start heavy` (500 fake players, frames of
  about 20ms) `carbon` added about 1ms a frame while instrumented and 2.5 to 3.5ms while recording. `all` doubled the frames it
  recorded, took over a minute to apply and again to remove, and made single frames of up to 90ms meanwhile.
- **A capture ends early** when its buffer is full: after 25 frames of `carbon` and 4 of `all` under that load.

## Oxide hooks

Unity and Ferrite share one list of hooks (`src/Carbon.Hooks/Carbon.Hooks.Generator/.rust/Rust.opj`, made for Unity) and one
protocol. They're still two DLLs, as Ferrite's engine types are named differently. `build_ferrite.bat` generates Ferrite's
by fitting the list to its build:

```
Carbon.Hooks.Generator --input Rust.opj --port-from <unity managed> --managed <ferrite bin> --output <Carbon.Hooks.Oxide>/src-ferrite
```

`--port-from` has to be the Unity build the list is made for. Positions, jump targets, renumbered locals and engine type
names are followed into Ferrite's build; hooks stacked on another hook move with it. A hook that can't be placed with
confidence is left out with a warning instead of being patched into the wrong spot. To look at it without generating:

```
Carbon.Hooks.Generator --input Rust.opj --old-managed <unity managed> --managed <ferrite bin> --trust-old-baseline --check
```

To have .NET validate the hooks, build with `HOOKGEN` and install every hook on a running server (`ferrite-cli --csharp`).

A build made with `PINNED_HOOKS` as well (`build.cs Debug "HOOKGEN%3BPINNED_HOOKS" <tag> -ferrite`) never downloads hooks: it
always loads the ones it shipped with, whatever `SelfUpdating.HookUpdates` says.
