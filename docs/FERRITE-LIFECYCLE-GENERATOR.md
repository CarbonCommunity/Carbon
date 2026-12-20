# Ferrite Lifecycle Generator

`Carbon.FerriteLifecycle.Generator` emits `Ferrite.Generated.Lifecycle.ScriptTables`, a
`Ferrite.Lifecycle.ScriptTableProvider` that returns precomputed `ScriptType` tables for
MonoBehaviour plugins. For supported types, lifecycle metadata and dispatch tables are generated
at compile time, eliminating runtime reflection for table construction and callback discovery.
Types that cannot be represented safely retain Ferrite's reflection fallback.

The generator is an incremental source generator and is also compiled into Carbon.Common for
plugin compilation. Generated source is written to `FerriteLifecycleTables.g.cs`.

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
are ignored. Non-public methods are included; generated accessors use `UnsafeAccessor`, and
private methods on base levels are not treated as `SendMessage` candidates.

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
fail plugin compilation. A failure while generating one type skips that type and does not stop
generation for other types.

Types are skipped when they are:

- open generic MonoBehaviour types, including non-generic nested types inside generic containing
  types; non-generic types derived from closed generic base types are supported when their
  signatures can be represented safely;
- file-local;
- obsolete as error;
- inaccessible to generated code;
- contain a dispatch signature that cannot be emitted safely; or
- reference an inaccessible `RequireComponent` type.

Private nested parameter types and other inaccessible signatures therefore fall back for the
whole type rather than producing a partial table.

Generated code is ordered deterministically: types are sorted by fully qualified name and
diagnostics follow that order. Tables use a dictionary lookup in `Create(Type)` so runtime lookup
does not scan the table list.

## Generated code versioning

Generated types and the provider carry
`[GeneratedCode("Carbon.FerriteLifecycle.Generator", "1.1.0")]`. Bump the generator version when
the generated schema or dispatch contract changes.

## Tests

```
dotnet test src/Carbon.Tools/Carbon.FerriteLifecycle.Generator.Tests/Carbon.FerriteLifecycle.Generator.Tests.csproj -c Release -f net10.0
dotnet test src/Carbon.Tools/Carbon.FerriteLifecycle.Generator.Tests/Carbon.FerriteLifecycle.Generator.Tests.csproj -c Release -f net11.0 -p:FerriteNet11=true
```

Set `FERRITE_REFS_DIR` to Ferrite's managed `bin` directory to run the real-reference compile
test. The CI workflow also builds Carbon for Ferrite and checks that the deployed
`Carbon.Common.dll` contains the generated provider marker.

The suite keeps separate evidence layers:

| Layer | What it proves |
| --- | --- |
| Golden snapshots | Generated source changes are intentional and deterministic |
| Reflection parity | Generated dispatch matches Ferrite's reflection oracle |
| Compilation tests | Generated source compiles against the target surface |
| Real Ferrite smoke | Integration works in the actual runtime |

Golden fixtures are component types under `Fixtures/` (`BasicComponent.cs` and
`AdvancedComponent.cs`) and committed output lives in `Snapshots/`. The snapshot test compiles
the fixture, runs the generator, normalizes line endings, and compares the full source without
sorting it. Regenerate snapshots only when the generated contract intentionally changes:

```
FERRITE_LIFECYCLE_UPDATE_SNAPSHOTS=1 dotnet test src/Carbon.Tools/Carbon.FerriteLifecycle.Generator.Tests/Carbon.FerriteLifecycle.Generator.Tests.csproj -c Release -f net10.0
```

Review the resulting `.g.cs` diff before committing. Exhaustive parity tests also cover every
ordered subset of representative overloads and the numeric source/target conversion matrix.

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
| Compile | 3579 ms | 206 ms |
| Generated source / assembly | 1.82 MB / 403 KB | 0 B / 46 KB |
| Cold table creation | 0.20 ms, 139 B/type | 10.69 ms, 18.3 KB/type |
| `UpdateOne` | 3.93 ns/call | 19.36 ns/call |
| `Invoke(OnDestroy)` | 3.74 ns/call | 18.65 ns/call |
| `SendMessage(Take, int)` | 26.51 ns/call, 0 B | 183.64 ns/call, 96 B |
| `SendMessage(Take, object)` | 9.29 ns/call, 0 B | 123.92 ns/call, 192 B |

The generator trades a one-time compile cost and larger assembly for much cheaper cold table
creation and steady-state dispatch, with no per-call allocation on generated `SendMessage` paths.
These are illustrative local numbers, not CI thresholds; compare medians on the target machine.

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
set and fallback warnings, then stops the server. Run it from Git Bash on Windows:

```
bash tools/benchmarks/ferrite-lifecycle/run-server-benchmark.sh --mode ferrite-generated --server "<server directory>" --timeout 120
bash tools/benchmarks/ferrite-lifecycle/run-server-benchmark.sh --mode ferrite-reflection --server "<server directory>" --timeout 120
bash tools/benchmarks/ferrite-lifecycle/run-server-benchmark.sh --mode unity --server "<server directory>" --timeout 120
```

Example local run with the same 4500/1337 map and plugin sources:

| Mode | Startup | Plugins ready | Plugins | Peak | Fallback warnings |
| --- | ---: | ---: | ---: | ---: | ---: |
| Unity baseline | 93.7 s | 90.5 s | 25 | 6504 MB | 0 |
| Ferrite generated | 48.4 s | 46.4 s | 26 | 5120 MB | 7 |
| Ferrite reflection | 49.9 s | 48.8 s | 26 | 5111 MB | 2 |

The Unity baseline rejected Ferrite's navmesh and rebuilt it, so its startup is not a pure engine
comparison. Both logs show the same 24 loaded plugin names; the batch counter differs (25 vs 26),
which appears to be a Carbon build accounting difference. Use these numbers as an integration
smoke test, not as a generator microbenchmark.

Use the same `--identity`, `--seed` and `--world-size` for all three modes. Copy the
`proceduralmap.<world-size>.<seed>.<protocol>*` files into each server's
`server/<identity>/` directory before running so every mode loads the same world. Use a
dedicated benchmark identity (for example `my_server_identity`) so a run does not touch a live
save.

Run each mode several times and compare medians. Startup wall time is dominated by world and
plugin loading, so use it for integration-level regressions; use the microbenchmark for the
generator's isolated table-creation and dispatch cost.

`FER3002` is a warning, not an error: the generator intentionally skips types that generated code
cannot access or whose dispatch signature cannot be emitted safely, and Ferrite falls back to
reflection for those types. A reflection-mode run emits no `FER3002`; a generated run emits it
only for intentional fallback cases, plus a runtime notice when the fallback table is first used.
