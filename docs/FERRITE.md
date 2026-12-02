# Carbon for Ferrite

Ferrite is Rust's .NET 11 server (no Mono, no `UnityEngine` assemblies). Carbon builds for it as a flavor alongside the
Unity one: `-p:CarbonFerrite=true` targets `net11.0` for any CPU, defines `FERRITE` and references `rust/ferrite/bin`.

## Building

- `tools/build/win/update_ferrite.bat` (or `linux/update_ferrite.sh`) downloads the server's `bin/` into `rust/ferrite`
  and publicizes it. The Steam branch is `new-engine` (public).
- `tools/build/win/test_server.bat -ferrite` (the `Test Server (Ferrite, …)` launch profiles on `Carbon.Ferrite`) builds
  Carbon for Ferrite, deploys it into a `new-engine` server under `.tmp/servers/new-engine` and starts it, starting it
  again when Carbon installed into Rust's assemblies and quit.
- `build_debug_ferrite`, `build_release_ferrite`, `build_minimal_ferrite` build through `src/Carbon.Ferrite.slnf` into
  `release/.tmp/<Config>.Ferrite` and archive as `Carbon.<OS>.<Config>.Ferrite`. `-vanilla` combines.
- Shared code uses `Engine.X` for a qualified engine type (`UnityEngine` or `Ferrite`, `src/.msbuild/EngineGlobalUsings.cs`)
  and `#if FERRITE` where the runtimes differ.

## Install and boot

The archive holds `carbon/` and `HarmonyMods/Carbon.Ferrite.dll`. Rust's mod loader runs that DLL before the server
starts; it resolves Carbon from `carbon/managed` and runs `Carbon.Preloader` as Doorstop does on Unity.

Ferrite can't replace a loaded assembly, so Carbon.Startup writes to Rust's files on disk what it patches in memory under
Doorstop (publicizing, the `Init_Tier0` call, package fields, modifiers) and keeps Rust's copies in
`carbon/ferrite/original`. Each patched file carries an `AssemblyMetadata("Carbon.Install", …)` fingerprint. When it
doesn't match (first install, a Rust update, a Carbon change to what's patched) Carbon patches the files and quits so the
host restarts the server on them; `-carbon.noquit` keeps it running without Carbon instead. `-carbon.disable` starts
Rust without Carbon; the patched files stay valid.

To remove Carbon, delete `carbon/` and `HarmonyMods/Carbon.Ferrite.dll` and verify the game files in Steam.

## Plugins and extensions

- Plugin sources go through Ferrite's `ModFix.FixSource` and compile against `bin/` and .NET's runtime folder with the
  server's preprocessor symbols. Files importing `UnityEngine` also import `Ferrite`.
- Each plugin loads into its own collectible `AssemblyLoadContext`, unloaded once a recompile supersedes it.
- Extensions, modules and hook assemblies built for Unity go through `ModFix.FixAssembly` and load once each into the
  default context; a changed extension needs a restart.
- Plugin libraries (`//Reference: X`) go in `carbon/managed/lib`. A library built for Unity is adapted with
  `ModFix.FixAssembly` once, and plugins compile against the same adapted bytes that run. In the server's `bin/`, anything
  that loads a library before Carbon gets it unadapted.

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
on disk (`Assembly-CSharp` and the like) load before Carbon and can't be profiled. Profiler charts are drawn by a
managed canvas (`Graphics.Canvas.cs`) on every platform.

## Oxide hooks

`src/Carbon.Hooks/Carbon.Hooks.Generator/.rust/Rust.Ferrite.opj` is the Oxide project fitted to Ferrite's build. After a
Rust update, check it against the new `bin/` with the previous build as the map:

```
Carbon.Hooks.Generator --input Rust.Ferrite.opj --managed <ferrite bin> --old-managed <previous bin> --check
```

`--old-managed` may be a Unity build: engine names and compiler-generated names compare equal, and Ferrite's profiler
samples are skipped. `--trust-old-baseline` re-anchors from the old build even where its hash is stale. Hooks placed in
code a Simple base hook generates need the base hook's emitted instruction count, which the checker can't know; place
those by hand. Generate with `--managed <ferrite bin> --output src/Carbon.Hooks/Carbon.Hooks.Oxide/src-ferrite` (Unity's generated hooks stay in `src`), build with
`HOOKGEN`, and install every hook on a running server (`ferrite-cli --csharp`) to have .NET validate them.
