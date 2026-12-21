# Ferrite Lifecycle Generator

`Carbon.FerriteLifecycle.Generator` emits `Ferrite.Generated.Lifecycle.ScriptTables`, a
`Ferrite.Lifecycle.ScriptTableProvider` that returns precomputed `ScriptType` tables for
MonoBehaviour plugins. For supported types, lifecycle metadata and dispatch tables are generated
at compile time, eliminating runtime reflection for table construction and callback discovery.
Types that cannot be represented safely retain Ferrite's reflection fallback.

The generator is an incremental source generator and is also compiled into Carbon.Common for
plugin compilation. Each table is emitted to its own `FerriteLifecycleTable.<Name>.g.cs` file and
the provider is emitted to `FerriteLifecycleTables.g.cs`. Tables are tracked independently, so
editing one component type re-emits only that type's table; the provider is regenerated only when
the set of table registrations changes. Added, removed and changed types are covered by generator
driver tracking tests.

## Compatibility guarantees

1. Generated dispatch must preserve Ferrite's reflection semantics for the supported surface.
2. Unsupported types must retain the original reflection behavior for the entire type.
3. Generator failures must not prevent plugin compilation or silently produce incomplete tables.

## Supported callbacks

No-argument callbacks:

- `Awake`, `OnEnable`, `OnDisable`, `OnDestroy`, `OnApplicationQuit`
- `OnBeforeTransformParentChanged`, `OnTransformParentChanged`, `OnTransformChildrenChanged`
- `Start` returning `void` or `System.Collections.IEnumerator`
- `FixedUpdate`, `Update`, `LateUpdate`

Argument callbacks:

- `OnCollisionEnter`, `OnCollisionStay`, `OnCollisionExit` with `Ferrite.Collision`
- `OnTriggerEnter`, `OnTriggerStay`, `OnTriggerExit` with `Ferrite.Collider`
- `OnJointBreak` with `float`

Flag-only callbacks:

- `OnApplicationFocus`, `OnBecameVisible`, `OnBecameInvisible`, `OnAnimatorMove`

## Dispatch rules

Dispatch walks the type hierarchy from the most-derived class toward `MonoBehaviour`, stopping
before `MonoBehaviour` itself. Within each type, declared ordinary instance methods are
considered in declaration/metadata order. Static, generic and compiler-generated/special methods
are ignored. Non-public methods are included. Methods accessible from the generated table assembly
(public and accessible internal methods) are called directly with typed parameters; methods that
need unsafe access use `UnsafeAccessor`, and private methods on base levels are not treated as
`SendMessage` candidates.

### `Send`

- The selected method is the first declaration with the requested name that has zero or one
  parameter. Declarations with more parameters are skipped during selection.
- A zero-parameter method is invoked when usable.
- A one-parameter method is invoked only when `value` is non-null and matches the parameter by
  runtime type or assignability (`is` pattern semantics). `Nullable<T>` matches its underlying
  `T` pattern; a null value does not match.
- `Send` does not perform numeric widening and does not expand `params` element values.
- If a matching name is found, the generated handler returns `true`; `called` is set only when
  the selected method is actually invoked.

### `SendMessage`

- The first declaration at the most-derived type containing the name decides the call shape.
  That first declaration wins even when it has a different list of overloads.
- A zero-parameter first declaration invokes that method and returns immediately.
- A first declaration with more than one parameter reports `MessageArgumentCount` and does not
  dispatch to other overloads.
- A one-parameter first declaration with `ref`/`out`/`in` reports `MessageByRef`. A null value
  for a one-parameter first declaration reports `MessageArgumentCount`.
- Candidate overloads are collected from the first declaration's type and its bases: same name,
  exactly one non-by-reference parameter, excluding private methods from base levels. Duplicate
  candidate signatures are collapsed by rendered parameter type, keeping the first occurrence.
- Candidate order is deterministic. More specific parameter types come first using
  assignability, interfaces, variance and numeric widening. Ties retain the original
  most-derived-then-declaration order, which makes ambiguous interface overloads resolve to the
  first declaration encountered.
- For a one-parameter first declaration, Ferrite's special `int`/`float`/`double` conversion
  cases are attempted before the general candidate list. Candidates then try exact/assignable
  pattern matching first (with `Nullable<T>` matching its underlying type), followed by allowed
  numeric widening. `params` element expansion is attempted after all non-`params` candidates.
- If no candidate matches, `MessageNotFound` is reported. Coroutine-returning callbacks are
  started through `StartCoroutine` when dispatched through `SendMessage`.

## ScriptType attributes

- `DefaultExecutionOrder`: inherited. The most-derived matching attribute wins; its constructor
  value is emitted as the base execution order.
- `DisallowMultipleComponent`: not inherited. Only an attribute on the type itself applies.
- `RequireComponent`: inherited. Attributes are collected from the most-derived type toward the
  base, in attribute order within each type. All constructor arguments are flattened in order,
  duplicates are preserved, and one to three required types per attribute are supported.

If an attribute references an inaccessible type, the whole table is skipped so Ferrite can use
its reflection fallback instead of silently changing behavior.

## Fallback policy

A table is emitted only when the complete type can be represented safely. A skipped type is
never partially registered: no table is emitted for it and no provider entry is added, so Ferrite
must use the original reflection path for the entire type. Skipped types are reported as
`FER3002`; unexpected generation failures are reported as `FER3001`. Both are warnings and do not
fail plugin compilation unless the compilation promotes warnings to errors; projects using
`TreatWarningsAsErrors` can suppress intentional fallbacks with `NoWarn` for `FER3001`-`FER3003`.
A failure while generating one type skips that type and does not stop generation for other
types.

A skipped type that declares `FixedUpdate`, `Update` or `LateUpdate` callbacks also reports
`FER3003`. `FER3003` identifies fallback tables that run on hot per-frame paths, so the fallback
cannot quietly become a steady-state cost. It is a warning, not an error, and does not change the
semantics of `FER3002`.

Types are skipped when they are:

- open generic MonoBehaviour types, including non-generic nested types inside generic containing
  types; non-generic types derived from closed generic base types are supported when their
  signatures can be represented safely;
- file-local;
- obsolete as error or marked with a custom `ObsoleteAttribute.DiagnosticId`;
- experimental, or derived from an experimental, inaccessible or ref-like base level;
- inaccessible to generated code;
- contain a dispatch signature that cannot be emitted safely; or
- reference an inaccessible `RequireComponent` type.

Private nested parameter types and other inaccessible signatures therefore fall back for the
whole type rather than producing a partial table. Members that are obsolete or experimental,
constructors on types with `required` members, and other non-directly-callable callbacks use
`UnsafeAccessor`; unbound partial method definitions are ignored, and tuple parameters are
rendered as `ValueTuple` types and patterns.

Each type's table and its `FER3001`/`FER3002`/`FER3003` diagnostics are emitted independently in
deterministic compilation-tree order. Provider registrations are sorted by fully qualified name.
Tables use a dictionary lookup in `Create(Type)` so runtime lookup does not scan the table list.

## Generated code versioning

Generated types and the provider carry
`[GeneratedCode("Carbon.FerriteLifecycle.Generator", "1.1.0")]`. Bump the generator version when
the generated schema or dispatch contract changes. Ferrite's current `ScriptTableProvider` ABI
does not expose a runtime handshake: compatibility is enforced by compiling generated tables
against Ferrite references and by the gated real-runtime differential tests. Contracts and
known gaps are tracked in [FERRITE-LIFECYCLE-INVARIANTS.md](FERRITE-LIFECYCLE-INVARIANTS.md).

## Tests

```
dotnet test src/Carbon.Tools/Carbon.FerriteLifecycle.Generator.Tests/Carbon.FerriteLifecycle.Generator.Tests.csproj -c Release -f net10.0
dotnet test src/Carbon.Tools/Carbon.FerriteLifecycle.Generator.Tests/Carbon.FerriteLifecycle.Generator.Tests.csproj -c Release -f net11.0 -p:FerriteNet11=true
```

Set `FERRITE_REFS_DIR` to Ferrite's managed `bin` directory to run real-reference compile and
real-runtime tests. The real-runtime tests load the actual `Ferrite.Engine.dll`, compare
generated dispatch with `ReflectionScriptType`, verify `ScriptRegistry` provider selection,
`ForgetForReload`, duplicate type names across assemblies and concurrent lookup. The CI workflow
also builds Carbon for Ferrite and checks that the deployed `Carbon.Common.dll` contains the
generated provider marker.

The suite keeps separate evidence layers:

| Layer | What it proves |
| --- | --- |
| Invariants | [`FERRITE-LIFECYCLE-INVARIANTS.md`](FERRITE-LIFECYCLE-INVARIANTS.md) maps every G/R/B contract to executable tests |
| Golden snapshots | Generated source changes are intentional and deterministic |
| Seeded properties | Determinism, name uniqueness, sorted provider manifest, skip/diagnostic consistency and compilation across random component shapes |
| Reflection parity | Generated dispatch matches Ferrite's reflection oracle |
| Compilation tests | Generated source compiles against the target surface, language versions and nullable contexts |
| Semantic incremental | Base edits in another file, new partial parts, attributes, referenced-assembly replacement and accessibility changes match fresh generation |
| Real plugin corpus | Observed fallback shapes emit `FER3002`/`FER3003` deterministically |
| Real Ferrite runtime | Actual engine differential parity, provider selection, hot reload, duplicate-type and concurrent registry behavior |

Golden fixtures are component types under `Fixtures/` (`BasicComponent.cs` and
`AdvancedComponent.cs`) and committed output lives in `Snapshots/`. The snapshot test compiles
the fixture, runs the generator, normalizes line endings, and compares the full source without
sorting it. Regenerate snapshots only when the generated contract intentionally changes:

```
FERRITE_LIFECYCLE_UPDATE_SNAPSHOTS=1 dotnet test src/Carbon.Tools/Carbon.FerriteLifecycle.Generator.Tests/Carbon.FerriteLifecycle.Generator.Tests.csproj -c Release -f net10.0
```

Review the resulting `.g.cs` diff before committing. Exhaustive parity tests also cover every
ordered subset of representative overloads and the numeric source/target conversion matrix.
`GeneratorProductionReadinessTests` compiles `Fixtures/RealPluginCorpus.cs`, which mirrors the
private handler, private coroutine, nested private parameter-type and hot-fallback shapes found
in real plugins, and checks both diagnostics and incremental tracking across edits and
additions/removals.

## Performance validation

The microbenchmark compiles the same 501 component types twice, once with the generator and once
without it, then resolves the real Ferrite `ScriptRegistry` tables and measures:

- compile cost, generated source size and emitted assembly size;
- cold table creation (`ScriptRegistry.For`) median, p95 and allocated bytes per type;
- `UpdateOne`, `FixedUpdateOne` and `LateUpdateOne` dispatch cost and throughput;
- `Invoke` cost for `Awake`, `Start`, `OnEnable`, `OnDisable` and `OnDestroy`;
- `SendMessage` overload matching for `int`, `string`, `object`, `params` and a missing method;
- managed allocations and calls per second for every measured operation.

Run it with the .NET 11 SDK and Ferrite's managed references:

```
dotnet run --project src/Carbon.Tools/Carbon.FerriteLifecycle.Benchmarks/Carbon.FerriteLifecycle.Benchmarks.csproj -c Release -- "<Ferrite managed bin directory>"
```

Example local run on .NET 11, 501 component types:

| Metric | Generated | Reflection |
| --- | ---: | ---: |
| Compile | 4032 ms | 213 ms |
| Generated files / source / assembly | 502 / 1.29 MB / 354 KB | 0 / 0 B / 45.5 KB |
| Cold table creation | 0.21 ms, 139 B/type | 11.71 ms, 18.3 KB/type |
| `UpdateOne` | 4.24 ns/call | 28.71 ns/call |
| `Invoke(OnDestroy)` | 7.62 ns/call | 18.53 ns/call |
| `SendMessage(Take, int)` | 22.33 ns/call, 0 B | 181.16 ns/call, 96 B |
| `SendMessage(Take, object)` | 7.96 ns/call, 0 B | 191.81 ns/call, 192 B |

The generator trades a one-time compile cost and larger assembly for much cheaper cold table
creation and steady-state dispatch, with no per-call allocation on generated `SendMessage` paths.
Direct calls for accessible methods keep the generated source smaller than the earlier
`UnsafeAccessor`-only path. These are illustrative local numbers; use `--verify` for repeatable
regression thresholds:

```
dotnet run --project src/Carbon.Tools/Carbon.FerriteLifecycle.Benchmarks/Carbon.FerriteLifecycle.Benchmarks.csproj -c Release -- "<Ferrite managed bin directory>" --verify
```

`--verify` checks generated file count, source and assembly size, compile overhead, cold creation
speedup and allocation per type, dispatch speedups, and zero generated `SendMessage` allocations.
`--verify --soft-perf` keeps hard structural/correctness/allocation gates and reports dispatch,
creation and compile-speed regressions without failing the job; this is the shared-runner CI
mode. The CI `ferrite-build` job runs that soft-performance guard after downloading Ferrite
references.

Additional report-only benchmark modes:

```
dotnet run --project src/Carbon.Tools/Carbon.FerriteLifecycle.Benchmarks/Carbon.FerriteLifecycle.Benchmarks.csproj -c Release -- --refs "<bin>" --scaling
dotnet run --project src/Carbon.Tools/Carbon.FerriteLifecycle.Benchmarks/Carbon.FerriteLifecycle.Benchmarks.csproj -c Release -- --refs "<bin>" --realistic
```

`--scaling` compiles and measures `100 / 500 / 2000 / 5000` types plus one incremental-edit
latency per size. `--realistic` replaces empty methods with field-mutating methods and a
two-level component hierarchy. These are report modes for a stable machine (nightly/manual), not
hard PR gates; `--verify` remains for the fixed 501-type synthetic correctness/allocation guard.
The workflow's `scaling-benchmark` job runs `--scaling` on the weekly schedule and on manual
`workflow_dispatch`, never on normal PRs.

The benchmark also has a real-plugin smoke mode that collects plugin `.cs`/`.cszip` sources,
extracts component declarations into compilable stubs, and measures table creation and dispatch:

```
dotnet run --project src/Carbon.Tools/Carbon.FerriteLifecycle.Benchmarks/Carbon.FerriteLifecycle.Benchmarks.csproj -c Release -- "<Ferrite managed bin directory>" --plugin-sources "<plugin directory>"
```

It reports emitted generator diagnostics for the extracted corpus, so the current real plugin
sources can be checked for unexpected `FER3001` failures or new fallback cases. Add `--verify`
to fail the run when the extracted corpus produces no tables or any `FER3001` failure; this is a
manual/nightly corpus guard because it needs an external plugin directory. On the local
`rustds_new_engine` plugin set it extracts 10 components, generates 6 files (5 tables plus the
provider), and reports `FER3002=5`, `FER3003=1`, `FER3001=0`, matching the committed fixture.

Server measurements complement the microbenchmark. The Ferrite runtime supports
`CARBON_FERRITE_LIFECYCLE=reflection` as a diagnostic override that compiles plugins without the
lifecycle generator; the default is generated tables. Compare the same world and plugin set in
three modes:

| Mode | How |
| --- | --- |
| Unity baseline | Unity server with its normal Carbon build |
| Ferrite reflection | Set `CARBON_FERRITE_LIFECYCLE=reflection` before starting Ferrite |
| Ferrite generated | Start Ferrite without that variable |

`tools/benchmarks/ferrite-lifecycle/run-server-benchmark.sh` runs one mode, waits for
`Server startup complete`, records startup time, plugin batch time and count, sampled peak working
set and fallback warnings, optionally samples steady-state CPU/memory/FPS, then shuts down through
RCON. Run it from Git Bash on Windows:

```
bash tools/benchmarks/ferrite-lifecycle/run-server-benchmark.sh \
  --mode ferrite-generated --server "<server directory>" --timeout 180 \
  --steady-state 60 --load-command "<rcon load command>" --load-interval 1 \
  --graceful-shutdown 30 --csv results.csv
```

Steady-state behaviour:

- `--steady-state` samples the server once per second after startup.
- `--load-command` sends a command over RCON at the start of each `--load-interval` window;
  repeat it for multiple commands. Use commands that exercise the plugin workload under test.
- `--fps-command` defaults to Carbon's `avgfps` RCON command; every sample records the median,
  minimum, frame time and sample count. Set it to an empty string to disable FPS sampling.
- CPU time comes from Windows `wmic` process counters, not PowerShell; the runner computes CPU
  milliseconds, percent and consumed cores over the measured wall interval.
- The runner enables WebSocket RCON with a per-run generated password, saves, retries `quit`
  through RCON during the `--graceful-shutdown` window while waiting for the process to exit, and
  only then falls back to `taskkill /F`. `ShutdownGraceful=1` means the RCON shutdown completed.
- The RCON client is the C# `Carbon.RconCli` tool (`src/Carbon.Tools/Carbon.RconCli`), built once
  by the runner before starting the server. Set `DOTNET` to a specific .NET executable if needed.
  The protocol and CLI exit-code behaviour are covered by the xUnit `Carbon.RconCli.Tests`
  project; the CI benchmark-tooling job validates the shell scripts and runs those tests.

Example local smoke run on Ferrite (6 seconds steady state, `server.save` load every 2 seconds,
same 4500/1337 map and plugin set):

| Metric | Value |
| --- | ---: |
| Startup / plugins ready | 133.8 s / 131.9 s |
| Plugins / fallback warnings | 26 / 7 |
| Peak working set | 5665 MB |
| Steady-state working set | 5641 MB |
| Steady-state CPU | 22.36 s, 156.0%, 1.56 cores |
| Steady-state FPS (median / min) | 50.0 / 14.0 |
| Steady-state frame time | 20.00 ms |
| Load commands sent / FPS samples | 2 / 5 |
| Graceful shutdown | yes |

That startup includes Carbon's automatic update retry timeouts in this environment; earlier
three-mode runs (Unity / Ferrite generated / Ferrite reflection) completed in 93.7 s / 48.4 s /
49.9 s with peak working sets 6504 / 5120 / 5111 MB and 0 / 7 / 2 fallback warnings. The Unity
baseline rejected Ferrite's navmesh and rebuilt it, so its startup is not a pure engine
comparison. Both logs show the same 24 loaded plugin names; the batch counter differs (25 vs 26),
which appears to be a Carbon build accounting difference. Use these numbers as integration smoke
tests, not as a generator microbenchmark.

`tools/benchmarks/ferrite-lifecycle/run-server-benchmark-matrix.sh` runs all three modes
repeatedly and prints medians for startup, plugin readiness, memory, CPU, FPS/frame time, load
command count, fallback warnings and timeout indicators. Pass the same steady-state/load/RCON
options there; `--server-arg` is forwarded to every run.

Controlled comparison runbook:

- Use the same `--identity`, `--seed` and `--world-size` for all three modes. Copy the
  `proceduralmap.<world-size>.<seed>.<protocol>*` files into each server's
  `server/<identity>/` directory before running so every mode loads the same world.
- Use a dedicated benchmark identity (for example `my_server_identity`) so a run does not touch
  a live save, and pre-disable automatic updates / update retry timeouts in the server config or
  through `--server-arg` before measuring. Inspect the run log for update retries; a run whose
  startup contains retries is a smoke result, not a controlled startup measurement.
- Use an identical plugin set, warm-up, `--steady-state`, `--load-command`, `--load-interval`
  and `--fps-command` across modes. Run each mode at least three times and compare medians; a
  single run is integration smoke only.

Run each mode several times and compare medians. Startup wall time is dominated by world and
plugin loading, so use it for integration-level regressions; use the microbenchmark for the
generator's isolated table-creation and dispatch cost, and `--scaling` on a stable runner for
compile/incremental scaling trends.

`FER3002` is a warning, not an error: the generator intentionally skips types that generated code
cannot access or whose dispatch signature cannot be emitted safely, and Ferrite falls back to
reflection for those types. `FER3003` additionally flags skipped types that have `FixedUpdate`,
`Update` or `LateUpdate` callbacks, because those fallbacks execute every frame. A reflection-mode
run emits no `FER3002`; a generated run emits it only for intentional fallback cases, plus a
runtime notice when the fallback table is first used.
