# Ferrite Lifecycle Generator Invariants

This document is the contract between the lifecycle generator, the Ferrite runtime,
and the benchmark/CI tooling. Changes should be evaluated against these IDs rather than
against a general expectation that "it still works".

Status values:

- **Enforced**: covered by executable tests in PR CI.
- **Partially enforced**: covered by unit/fixture tests, with an explicit gap listed below.
- **External**: guaranteed by the Ferrite engine outside this repository; this repository
  validates compatibility by compiling against Ferrite references.

## Generator guarantees

| ID | Contract | Status | Verification |
| --- | --- | --- | --- |
| G1 | **Determinism.** The same source compilation and parse options produce byte-identical generated files and deterministic diagnostics. Hint names and `SafeName` values are collision-free. Provider registrations are unique and sorted by fully qualified type name. | Enforced | `GeneratorEdgeCaseTests.GeneratedSourceAndDiagnosticsAreDeterministic`, `GeneratorIncrementalTests.SimilarTypeNamesDoNotCollideInGeneratedFiles`, `GeneratorPropertyTests` |
| G2 | **Supported surface.** Only the documented component shapes, lifecycle callbacks, attributes and dispatch signatures are generated. Supported behavior is defined in [FERRITE-LIFECYCLE-GENERATOR.md](FERRITE-LIFECYCLE-GENERATOR.md). | Enforced | `GeneratorParityTests`, `GeneratorExhaustiveParityTests`, `GeneratorPropertyTests` |
| G3 | **All-or-nothing per type.** A type either gets a complete table or no table at all. Skip reasons are reported as `FER3002`; hot-path fallback additionally reports `FER3003`; unexpected generation failures report `FER3001` and skip only the failed type. No skipped type has a provider entry. | Enforced | `GeneratorProductionReadinessTests.RealPluginFallbackCorpusIsClassifiedAndMonitored`, `GeneratorPropertyTests`, `GeneratorEdgeCaseTests` |
| G4 | **Incremental correctness and isolation.** An incremental driver result equals a fresh generation after every edit. Unrelated edits keep existing tables cached; semantic changes to a base type, attributes, partial declaration, accessibility through a referenced assembly, or referenced-assembly members invalidate the affected table and nothing dependent on unrelated types. | Enforced | `GeneratorIncrementalTests`, `GeneratorSemanticIncrementalTests`, `GeneratorPropertyTests` |
| G5 | **Generated source compiles.** Generated source compiles against the supported .NET/Ferrite surface in both `net10.0` and `net11.0` test matrices and against real Ferrite references when `FERRITE_REFS_DIR` is set. | Enforced | `GeneratorEdgeCaseTests.GeneratedTablesCompileAgainstRealFerriteReferences`, `Build` helper in `GeneratorTests` |
| G6 | **Compatibility boundary.** Generated tables target the public `Ferrite.Lifecycle.ScriptTableProvider`/`ScriptType` surface and carry `[GeneratedCode("Carbon.FerriteLifecycle.Generator", "1.1.0")]`. A runtime API change is detected as a compile failure against Ferrite references. | Partially enforced | `GeneratorPropertyTests.GeneratedFilesCarryCurrentGeneratorVersionMarker`, real-reference compile test, real-Ferrite differential tests; runtime handshake does not exist in Ferrite today |
| G7 | **Failure containment and cancellation.** An exception while analyzing one type produces `FER3001` for that type without aborting other types. Cancellation is honored and propagated as `OperationCanceledException`. | Enforced | `GeneratorEdgeCaseTests` failure/cancellation tests |

## Runtime guarantees

| ID | Contract | Status | Verification |
| --- | --- | --- | --- |
| R1 | **Table selection and fallback.** A generated table is selected only for an exact matching `Type` in the provider. Types without a table use the original reflection path for the entire type. | Enforced | `GeneratorRealRuntimeTests.RealScriptRegistrySelectsProvidersAndHandlesForgetForReload` (generated, fallback and duplicate types against real `ScriptRegistry`) |
| R2 | **Dispatch parity.** For supported types, generated dispatch matches the reflection oracle for `Messages`, `CanCreate`, execution order, component attributes, lifecycle callbacks, `Send`, `SendMessage`, `params`, numeric conversion and coroutines. | Enforced | `GeneratorParityTests`, `GeneratorExhaustiveParityTests`, `GeneratorPropertyTests`, `GeneratorRealRuntimeTests.GeneratedDispatchMatchesRealFerriteReflectionRuntime` |
| R3 | **Hot reload and type identity.** Reloading tables must not leak stale tables across `ForgetForReload`, and two types with the same full name from different assemblies remain distinct `Type` identities. | Enforced | `GeneratorRealRuntimeTests.RealScriptRegistrySelectsProvidersAndHandlesForgetForReload` |
| R4 | **Thread safety and immutability.** Generated tables are per-type metadata; shared generated state is immutable and runtime synchronization remains owned by Ferrite's registry. Concurrent table creation must not return tables for a different type. | Partially enforced | Concurrent real-registry lookup test covers table selection; no direct engine stress guarantee or fallback counter |
| R5 | **Observability and version negotiation.** Current Ferrite exposes compile-time diagnostics (`FER3001`-`FER3003`) and runtime notices, but no generated-table version handshake or fallback invocation counter. This is an explicit gap requiring Ferrite engine support. | External / gap | Documented; no in-repo runtime change can provide it without changing Ferrite |
| R6 | **Reflection diagnostic override.** `CARBON_FERRITE_LIFECYCLE=reflection` bypasses generated tables without changing server behavior; the server benchmark uses it as the reflection baseline. | Enforced | Server benchmark runner, `run-server-benchmark-matrix.sh` |

## Benchmark guarantees

| ID | Contract | Status | Verification |
| --- | --- | --- | --- |
| B1 | **Benchmark correctness and separation.** Every measured generated/reflection scenario returns the same result before timing. Hard correctness gates and soft performance thresholds are reported separately. | Enforced | `Carbon.FerriteLifecycle.Benchmarks` result checks and `--verify` |
| B2 | **Scaling and representativeness.** The synthetic benchmark measures compile/table/dispatch scaling over increasing type counts and a non-trivial mixed workload; compile cost must scale predictably and generated source/assembly remain bounded. | Enforced | Benchmark scaling mode and perf guard |
| B3 | **Controlled server measurements.** Server comparisons use the same world, plugin set, load commands, warm-up and repeated runs; self-updating and world rebuilds are excluded or reported. A single run is a smoke test, not a performance proof. | Partially enforced | `run-server-benchmark.sh`, `run-server-benchmark-matrix.sh`, docs; dedicated runner baseline remains manual |
| B4 | **CI tiers.** PR CI runs deterministic correctness and fast guarded benchmarks with `--soft-perf` on shared runners. Longer fuzzing, scaling/realistic report modes, real-plugin corpus compilation and multi-run server benchmarks belong to nightly/manual runs. | Enforced | `.github/workflows/ferrite-lifecycle-generator-tests.yml`; benchmark `--scaling`, `--realistic`, `--plugin-sources`, matrix runner |

## Test layers

| Layer | Scope | Runtime budget |
| --- | --- | --- |
| Fast properties | Deterministic seeded model/source generation, name encoding, registration manifest, skip/diagnostic consistency, unrelated-edit invariance | Milliseconds to seconds |
| Incremental properties | Full vs incremental equivalence and semantic dependency invalidation | Seconds |
| Compile properties | Generated source compiles; reflection parity executes in-memory assemblies | Seconds |
| Real Ferrite differential | Compile against `FERRITE_REFS_DIR`, load actual Ferrite runtime, compare generated tables with Ferrite reflection | Seconds, gated on `FERRITE_REFS_DIR` |
| Microbenchmark | Dispatch, creation, allocation, compile cost and scaling | Manual / guarded CI |
| Server benchmark | Startup, steady-state CPU/FPS under load, graceful shutdown | Manual / dedicated runner |

## Explicit open gaps

- R5: Ferrite exposes no generated-table version handshake and no fallback-call counter.
  Generator-side versioning and compile-time ABI checks are covered; runtime telemetry needs
  a Ferrite engine change and is tracked here rather than hidden in a benchmark.
- G4: semantic invalidation across base edits, partial parts, attributes, referenced-assembly
  replacement and `InternalsVisibleTo` accessibility is covered by deterministic tests and
  seeded properties; longer fuzzing runs remain a nightly candidate.
- B3: server benchmark medians require a controlled runner with self-update disabled and a
  warmed world; local smoke results are deliberately not hard CI gates.
