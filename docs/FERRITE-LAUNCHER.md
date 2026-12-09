# RustCarbonDedicated: starting Ferrite servers with Carbon

**Status:** implemented on `carbon_3.0_bugfixes`, tested on Windows and Linux (Ubuntu 24.04 under WSL2).
**Scope:** the Ferrite flavor only (`-p:CarbonFerrite=true`). Carbon on Unity/Mono is unchanged.

## Summary

Carbon for Ferrite ships a small launcher, `RustCarbonDedicated(.exe)` (C#, compiled to native code with NativeAOT), next to Rust's
`RustDedicated(.exe)`:

| Start the server with  | You get                                                     |
| ---------------------- | ----------------------------------------------------------- |
| `RustDedicated`        | The vanilla server. Carbon isn't involved at all.           |
| `RustCarbonDedicated`  | The same server with Carbon, using the same arguments.      |

Carbon never writes to a file of the server outside `carbon/`. Both executables can run from the same install, one after
the other. Carbon also starts on the first launch: it no longer has to quit and restart after patching.

## Problem

On Unity, Doorstop runs Carbon before any game assembly loads. Carbon then patches Rust's assemblies in memory
(publicizing, the `Bootstrap.Init_Tier0` → `Carbon.Bootstrap.Initialize` call, package fields, modifiers) and Mono loads
the patched bytes.

On Ferrite, Carbon used to start from a Harmony mod (`HarmonyMods/Carbon.Ferrite.dll`). By the time Rust's mod loader
runs it, 15 of the 16 assemblies Carbon patches are already loaded in the default `AssemblyLoadContext`, which can't be
unloaded. .NET can't replace an assembly once it's loaded. So Carbon:

1. patched Rust's files in `bin/` on disk, keeping backups in `carbon/ferrite/original`;
2. quit the server so it started again on the patched files, after every install, Rust update, or change to the
   config or modifiers.

That caused two problems:

- **It modified the server install.** Once Carbon was installed, `RustDedicated` always started a patched server.
  Running vanilla meant removing Carbon and verifying the game files in Steam. Steam's own validation, and Rust updates,
  could also undo Carbon without any warning.
- **It quit the server.** The host saw a server that exited on its first start. Hosts that don't restart a server
  automatically got a server that was down.

## Requirements

1. Carbon must not create, change or delete any file outside `carbon/` in a Ferrite install. That covers `bin/`,
   `RustDedicated`, the runtimeconfig, and `HarmonyMods/`.
2. `RustDedicated` keeps starting a vanilla server from the same install.
3. Carbon starts on the first launch, with no quit or restart.
4. Rust's assemblies load already patched, before any game code runs, as they do under Doorstop.
5. No Harmony mod is needed to start Carbon.

## Design

### How Ferrite starts

`RustDedicated.exe` is a standard .NET app host: an 86 KB native executable. It finds the runtime that ships with the
server (`bin/<rid>/host/fxr/<version>/hostfxr`, framework in `bin/<rid>/shared/Microsoft.NETCore.App/<version>`) and runs
`bin/ferrite-server.dll` using `bin/ferrite-server.runtimeconfig.json`. There is no `deps.json`, so every DLL in `bin/`
goes on the runtime's **trusted platform assemblies** (TPA). The runtime binds an assembly name to its TPA path before
any other resolution step.

hostfxr's [native hosting API](https://github.com/dotnet/runtime/blob/main/docs/design/features/native-hosting.md) lets a
custom host do the same thing, and change runtime properties before the runtime starts:

```
hostfxr_initialize_for_dotnet_command_line(argv = [bin/ferrite-server.dll, args...], dotnet_root = bin/<rid>)
hostfxr_get_runtime_property_value / hostfxr_set_runtime_property_value
hostfxr_run_app
```

### What RustCarbonDedicated does

```
RustCarbonDedicated [server args]
│
├─ 1. Prepare: a child process (the launcher again, with CARBON_LAUNCHER_PREPARE=1)
│     hosts carbon/managed/Carbon.Ferrite.dll as an app on the server's runtime
│       └─ Carbon.Preloader: self-update
│       └─ Carbon.Startup: brings carbon/ferrite/patched up to date (FerriteInstall.Prepare)
│     non-zero exit → the launcher stops, and the server doesn't start
│
└─ 2. Run: hosts bin/ferrite-server.dll in-process, as RustDedicated does, after changing in memory:
        TRUSTED_PLATFORM_ASSEMBLIES  every entry with a file of the same name in carbon/ferrite/patched points there instead
        STARTUP_HOOKS                carbon/managed/Carbon.Ferrite.dll (placed before any existing hooks)
      └─ StartupHook.Initialize (before the server's Main)
           └─ installs Carbon's assembly resolver (carbon/managed, packages, hooks, modules, lib)
           └─ Carbon.Startup.Entrypoint.Attach: config, package manifests, Modifier.CollectAll (MODIFIERS_PATCHED)
      └─ the server boots and loads the patched Assembly-CSharp
           └─ Bootstrap.Init_Tier0 → Carbon.Bootstrap.Initialize: Carbon starts as it does on Unity
```

Preparing runs in its own process for two reasons. A process can start only one .NET runtime. And the patched files have
to exist before the server's runtime starts, because the TPA is read when the runtime starts.

`-carbon.disable` makes the launcher skip both changes and run the vanilla server, the same as `RustDedicated`.

### Patched assemblies (`FerriteInstall.Prepare`)

- **Inputs, all read-only:** the `bin/` assemblies listed in `Publicizer.PublicizedAssemblies` (*targets*), and the `bin/`
  assemblies that reference a target and override a member the publicizer opens up (*dependents*). Dependents must open
  their overrides too, or the runtime refuses to load their types.
- **Output:** `carbon/ferrite/patched/<file>`, each carrying `AssemblyMetadata("Carbon.Install", <fingerprint>)`.
- **Fingerprint:** SHA-256 of `PatchVersion`, publicizer ignores, whether Carbon.Bootstrap is present, the SHA-256 of
  every input file, injected package fields, and the modifier files. The inputs are also written to
  `carbon/ferrite/fingerprint.txt` for debugging. A file is patched again when its marker doesn't match, so a Rust update,
  a Carbon update or a modifier change takes effect on the next launch.
- **Cleanup:** files in `carbon/ferrite/patched` that are no longer inputs are deleted. The launcher swaps every DLL in
  that folder that matches a server assembly, so a leftover file would otherwise still load. A file that fails to patch
  is deleted as well, so a partial set never loads.
- **Writes** go to `<file>.tmp` first and are then moved over the target.

### File tasks on Ferrite

Startup's file tasks (the built-in list and package manifests: delete, move, rename, copy-if-empty) only change paths
inside `carbon/` on Ferrite (`Entrypoint.MayChange`). For example, the Oxide package's cleanup of `{rust_managed}/Oxide.*.dll`
and the move of `carbon/harmony` into `HarmonyMods` don't run there.

### Carbon at runtime

- `Defines.GetRustManagedFolder()` is the server's `bin` (`AppContext.BaseDirectory`), not the folder Assembly-CSharp
  loaded from.
- `Defines.GetRustPatchedFolder()` is `carbon/ferrite/patched`. `Defines.GetRustAssemblyFile(name)` returns the patched
  copy when there is one.
- Plugin compilation (`FerriteCompilation`, `ScriptCompilationThread`) and the extension and module resolvers check the
  patched folder before `bin`. Plugins then compile against the publicized members the server actually runs.

### Migrating from the in-place install

The first `Prepare` after an in-place install:

1. deletes `HarmonyMods/Carbon.Ferrite.dll`;
2. copies each backup in `carbon/ferrite/original` back into `bin/`, but only where the `bin/` file still carries Carbon's
   marker (a Rust update or a Steam validation may already have replaced it);
3. deletes `carbon/ferrite/original` and `carbon/ferrite/replaced`.

If a `bin/` input still carries the marker and no backup exists, `Prepare` fails and asks for a Steam file verification.
Patching an already-patched file would patch it twice.

These are the only writes outside `carbon/`, and they only undo what an older Carbon did.

## Layout

```
<server>/
  RustDedicated(.exe)            Rust: vanilla
  RustCarbonDedicated(.exe)      Carbon: src/Carbon.Launcher
  bin/                           Rust: never written
  carbon/
    managed/
      Carbon.Ferrite.dll         prepare app (Program.Main) and startup hook (StartupHook)
      Carbon.Ferrite.runtimeconfig.json
      ...
    ferrite/
      patched/                   Rust's patched assemblies
      fingerprint.txt
```

To remove Carbon, delete `carbon/` and `RustCarbonDedicated(.exe)`. You don't need to verify the game files.

## Components

| Where                                               | What                                                                             |
| --------------------------------------------------- | -------------------------------------------------------------------------------- |
| `src/Carbon.Launcher` (C#, NativeAOT)               | The launcher. Loads hostfxr with `NativeLibrary`, calls it through function pointers. On Linux and macOS restarts itself with the runtime's folder on the library path. |
| `src/Carbon.Components/Carbon.Ferrite`              | `Program` (prepare), `StartupHook`, `FrameworkResolver`. No server references.    |
| `Carbon.Startup` `FerriteInstall`, `Entrypoint`     | `Prepare` (patched folder, migration), `Attach` (in-server), `MayChange`.         |
| `Carbon.Preloader` `Entrypoint`                     | Sets a non-zero exit code when Startup fails on Ferrite.                         |
| `Carbon.Common` `Defines` and compilation           | Uses the patched folder first.                                                   |
| `tools/build/runners/build.cs`                      | Publishes the launcher when the build OS matches the target, and copies it into the Ferrite release root. |
| `.github/workflows/common-build.yml`                | A `launcher` job publishes it on `windows-latest` and `ubuntu-22.04`. The build job uses those (`CARBON_LAUNCHER_PREBUILT`). |
| `tools/build/win/test_server.bat -ferrite`          | Builds Carbon and the launcher, and starts the server through the launcher.      |

## Failure modes

| Situation                                                            | Result                                                                                            |
| -------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------- |
| No runtime found under `bin/`, or the launcher isn't next to `RustDedicated` | The launcher reports where it looked and exits with code 1.                                 |
| `carbon/managed/Carbon.Ferrite.dll` is missing                       | "Carbon isn't installed", exit code 1.                                                            |
| Preparing fails (patching, a missing dependency)                     | The server doesn't start. The output names the cause and points to `RustDedicated` for vanilla.   |
| No patched Assembly-CSharp after preparing                           | The launcher refuses to start rather than run Carbon half-loaded.                                 |
| `STARTUP_HOOKS` set without the TPA swap (by hand)                   | The hook sees the TPA doesn't point to the patched files, logs it, and does nothing.              |
| A second Carbon server on the same install while the first is running | If the fingerprint matches, nothing is written. Otherwise the patched files are in use and preparing fails. |

## Alternatives considered

- **Patch `bin/` in place and quit.** This was the previous design, rejected for the problems described above.
- **Add `STARTUP_HOOKS` to `bin/ferrite-server.runtimeconfig.json`.** The hook does run before any game assembly. But it
  changes a server file, and it can't redirect the TPA.
- **Restart the server from inside itself** with the same command line and environment. Reproducing the host's process
  (console, service manager, panel, signal handling) from inside the server isn't reliable.
- **Load patched copies from a startup hook through `AssemblyLoadContext.Resolving`.** That doesn't work: the runtime
  binds names on the TPA before it raises any resolution event.
- **Write the launcher in Rust.** The first version was a dependency-free Rust binary, cross-built in CI the way
  Carbon.Native is. It was ported to C# so the launcher is in the same language as the rest of Carbon.

### Why NativeAOT

The launcher has to run before any runtime exists, and it has to own the process the server runs in, so it must be a
native executable. NativeAOT compiles the C# launcher into one: about 1.3 MB on Windows, with no runtime of its own on disk.

A managed launcher running on the server's runtime, through an app host that finds the runtime next to it
(`AppHostDotNetSearch=AppRelative`), wouldn't work. A process can only host one CoreCLR runtime, so the server would have
to run as a child process started by `RustDedicated`. There the TPA can't be changed without a native host.

Consequences of NativeAOT:

- **The library path (Linux, macOS).** Rust's `RustDedicated` there is a shell script: it puts `bin/<rid>` first on
  `LD_LIBRARY_PATH` (`DYLD_LIBRARY_PATH` on macOS), because Steam's API loads `steamclient.so` by its bare name, then
  `exec`s the real server. The loader reads that variable only when a process starts, so when it doesn't start with the
  runtime's folder the launcher `execve`s itself with it set (`NativeLibraryPath`, same pid, arguments and streams).
  `CARBON_LAUNCHER_LIBRARY_PATH` marks the restarted process, so it can't loop. Without this Steam fell back to
  `~/.steam/sdk64/steamclient.so` where steamcmd is installed, and fails where it isn't.
- **Two runtimes in one process.** The launcher's NativeAOT runtime stays loaded while CoreCLR runs the server. The launcher
  doesn't touch anything process-wide that CoreCLR owns: no Ctrl+C handler, no `PosixSignalRegistration`, no EventSource.
  Shutdown behaves as it does with `RustDedicated`: `quit` saves and exits with the same code (-1).
- **No cross-OS builds.** NativeAOT can't build a Windows executable on Linux or the reverse. CI publishes each one on its
  own OS (`launcher` job). Local builds publish the one matching the machine.
- **Native toolchain.** Publishing needs the platform linker: Visual Studio's C++ tools on Windows, clang on Linux.
- **glibc.** The Linux binary needs the glibc of the machine that built it, or newer. CI builds it on Ubuntu 22.04
  (glibc 2.35).

## Testing

Tested on Windows with the `new-engine` branch in `.tmp/servers/new-engine`, starting from an in-place install:

1. `RustCarbonDedicated` restored the 16 files, removed the Harmony mod, patched to `carbon/ferrite/patched` and started
   Carbon on the first launch. Carbon modifier data saved by the previous install loaded.
2. The SHA-256 of each `bin/` file matched Rust's originals.
3. `RustDedicated` then booted the same install vanilla: no Carbon output, and the managed directory was `bin`.
4. `RustCarbonDedicated` again: "patched for this Carbon" (no re-patch). The hashes of `bin/` and `RustDedicated.exe`
   were unchanged after all three runs.

These four runs used the Rust launcher. The C# launcher then repeated a warm Carbon start: it started Carbon, modifier
data loaded, and `bin/` stayed unchanged. A `quit` over RCON saved and exited with -1, the same as `RustDedicated`.

On Linux (Ubuntu 24.04, WSL2, `new-engine` from steamcmd, a `DebugUnix` Ferrite build and the launcher published on the
same machine, glibc 2.34 needed), each start was stopped with a signal sent to its process group, as Ctrl+C or a service
manager would:

| Start                    | Signal  | Result                                                                                  |
| ------------------------ | ------- | --------------------------------------------------------------------------------------- |
| `RustDedicated`          | SIGINT  | Saved, exited 0 (the baseline)                                                          |
| `RustDedicated`          | SIGTERM | Saved, exited 0                                                                         |
| `RustCarbonDedicated`    | SIGINT  | Carbon started (16 patched assemblies), plugin data and the server saved, exited 0      |
| `RustCarbonDedicated`    | SIGTERM | Same                                                                                    |

The launcher's own runtime installs signal handlers when it starts the prepare process; the server's runtime handles
SIGINT and SIGTERM first and Rust's graceful stop runs exactly as it does under `RustDedicated`. The SHA-256 of every
file in `bin/` was unchanged after all runs. Before the library path fix the server's `steamclient.so` didn't load (see
"The library path" above).

A shell starts background jobs with SIGINT ignored, and .NET keeps an inherited ignore: start test servers with
`env --default-signal=INT` or from a terminal, or SIGINT does nothing under either executable.

Not tested yet: file permissions in the CI archive, self-updating while the prepare process holds Carbon's DLLs open,
and the CI `launcher` job.
