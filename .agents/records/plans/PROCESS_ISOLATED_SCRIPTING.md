# Process-isolated scripting and locked package assets

Approved for `perf/accelerate-script-compilation` and Draft [PR #137](https://github.com/Wolfiora/InnoEngine/pull/137). The starting implementation is `3314d4e4e7609b116dd1d4c14ca041b86145af5b`. #130 measurements remain historical until reproduced against the corresponding new revision.

## Product contract

- Users open one Editor and one project through the existing launcher. The project lock, CLI discovery endpoint, session identity, automation receipts, History and documents belong to that Editor. Play, Preview, Reload Scripts, Reload Plugins, Build/Export, project switches and shutdown retain their normal entry points. No second app, SDK install, port or launch configuration is required from the user.
- The packaged Editor supplies and manages a private, matching script execution entry. The public Build CLI stays independently runnable and emits the target's complete Player closure. Editor process supervision is absent from that closure. A standard shipped Player starts with the existing product entry and executes the baked code in the target's normal runtime.
- Project script saves, structural changes, plugin changes and package changes use the same complete-generation publication. No IL editing, CLR patching, Editor in-process fallback, old plugin API forwarding or dual-reader schema. Equal active inputs reuse the result without launching or activating a generation.
- Existing gameplay C# source keeps ordinary Runtime calls wherever the data remains local. Extension surfaces that expose actual Editor objects, native handles or cross-owner reflection are replaced and all current callers and fixtures move with them. Old plugin compatibility is outside the scope. Preserve stable identity and Missing recovery for current-format project data.
- Prepare the candidate without revoking old execution, then publish at the existing owner/frame boundary. Failure before publication leaves the old worlds, catalog, registrations and documents authoritative. Retire an obsolete process only after revoking its access to host resources. A script crash or retained reference cannot require restarting the Editor in order to clear its private memory.

## Owners and dependency direction

| Owner | Inputs | Completion boundary |
|---|---|---|
| Build | Project declarations, effective SDK, target, NuGet inputs and current lock | Publishes validated package graph and deployment assets. Never asks Runtime or Editor for restoration. |
| Compiler | Immutable source, framework, package and API inputs | Emits complete immutable managed artifacts, stable type facts and diagnostics. Never starts the execution process or resolves NuGet sources. |
| Reload | Frozen compiled closure, compatibility checks and generation participants | Determines whether to reuse or replace. Owns candidate publication, compensation, process slot accounting, confirmed retirement and artifact leases. It has no UI dependency. |
| Editor | Existing actions and tickets, frame admission, project lease and authoring ownership | Owns document and UI authority and coordinates safe-point publication. Keeps public CLI/MCP connections and preserves their ownership and outcome semantics. |
| Script execution | Exact closure, local Runtime services/worlds, scoped Editor extension inputs | Owns project CLR code, Script/Plugin registrations and per-generation state. Exposes operations and data only. Starts work against host resources only after publication. |
| Platform composition | Installed Editor/worker identity, process and presentation capabilities | Supplies the concrete lifetime and output transport to the managed owners. Changes to existing platform, adapter or backend implementation require a reproduced blocker and a reported minimum interface change. Extern and generated BGCS output remain untouched. |

Reuse Core IO leases and atomic directory publication, Core Collections dependency ordering, Core Identity addresses, Core Events, Core Serialization and existing reference recovery. Keep domain authority in the existing module. The same command and history model serves UI and attached automation. No second catalog, undo log, package manager or event bus.

## Target file tree and change map

Names under new directories are proposed owner boundaries. Add only files required by the implemented slice. Verify project references and classifications with architecture validation before moving callers.

```text
.agents/
  rulebook/domains/
    identity-reload.md                      Retirement proof by hosting boundary
    plugins.md                              Scripted plugin lifetime in its execution host
  records/plans/PROCESS_ISOLATED_SCRIPTING.md
  records/acceptance/                       Revisioned evidence, existing index
build/pipeline/Inno.Build/
  Scripting/
    SdkScriptCompilationEnvironment.cs      Existing SDK provider and package entry point
    ScriptPackageInputs.cs                  Canonical restore fingerprint
    ScriptPackageSnapshot.cs                Build-owned lock and asset publication
    ScriptPackageSnapshotStore.cs           Leases, lookup, integrity and budget
  Game/GameBuildPipeline.cs                  Consume the target's immutable closure
src/runtime/scripting/
  Inno.Scripting.Compiler/
    ScriptPackageAssets.cs                  Neutral compile and deployment asset materialization
    IScriptCompilationEnvironmentProvider.cs
    Compilation/
      ScriptPackageResolver.cs               Per-assembly construction and conflict checks
      ScriptProjectGenerator.cs              Project the same captured source and package inputs
      ScriptCompilerEngine.cs                Incremental compilation against complete inputs
      ScriptArtifactCache.cs                 Owned artifact leases and bounded eviction
  Inno.Scripting.Execution.Contracts/      Internal protocol, identity and transport-neutral records
  Inno.Scripting.Reload/
    ScriptReloadHost.cs                     Replace in-process project generation publication
    Execution/                             Process slots, readiness, publication and retirement
src/composition/editor/
  Inno.Editor.Application/Product/
    EditorProjectComposition.cs             Inject supervisor into official project composition
  Inno.Editor.ScriptExecution/              Compose existing Runtime and scoped extensions in worker
entry/InnoEngine.Editor/
  Program.cs                                Private execution dispatch or packaged sibling entry
src/editor/
  features/Inno.Editor.Scripting/Runtime/
    EditorScripting.cs                       Tickets, diagnostics and frame-safe admission
  features/Inno.Editor.PlayMode/Runtime/      World control, stepping, input and output generations
  features/Inno.Editor.Scene/Documents/      Authoring owner, detached world state and reconciliation
  features/Inno.Editor.Animation/            Exercise document and Play-side actions
  framework/Inno.Editor.Interactions/       Reuse neutral actions, queries, extension builders, events
  presentation/Inno.Editor.Avalonia/        Host panel views and present Preview/Game output
  automation/Inno.Editor.Automation/        Same public session, request IDs and result receipts
tools/Inno.Tooling.Architecture/             Classify projects and verify new dependency direction
tests/
  build/pipeline/Inno.Build.Tests/           SDK and lock/cache invalidations
  runtime/scripting/                        Protocol, compile and process lifetime tests by owner
  editor/features/Inno.Editor.Scripting.Tests/
  product/fixtures/                         Real authoring project, plugin and packaged journeys
benchmark/
  editor/features/                          Paired scripting latency and resource measurements
InnoEngine.sln                              Authored projects at their actual architectural owners
```

Pick the private launch entry through production composition after proving the macOS and Windows layouts. A private role must require the authenticated Editor-owned session. It does not acquire a Project lease, advertise a public CLI session or open an Editor window. Keep the execution contracts independent of the Editor, Build, Roslyn and backend types. Keep the runtime game loop, animation, physics and per-object reads/writes local to the executing world.

## Phase 1 · Resolve and freeze NuGet dependencies

1. Preserve the current exact direct version syntax, per-assembly effective package requirements, upstream compatibility and duplicate managed assembly checks. Group only equivalent SDK requests. Use SDK-selected compile and runtime assets and retain current diagnostics for unsupported native, satellite or runtime target assets until actual deployment support exists.
2. Separate author-owned dependency lock and machine-owned materialization. Use the SDK's resolved package graph and hashes to write a deterministic lock for each distinct supported restore input. The lock is project data and contains stable package/configuration identities and content identities only. Absolute SDK and package paths, feed authentication, and restore scratch files stay out of project data. Within the project, compiled code, IDE references and execution consume the matching immutable asset snapshot. Build target variants pin their matching TFM/RID rather than consuming Editor host assets.
3. Key evaluated assets by canonical direct requirements, the relevant lock entry, selected SDK and `global.json`, TFM/RID, effective restore mode, source/configuration/package-root inputs, and the restore recipe. Track the existence and content of files that may be added at any relevant precedence level. Include inherited NuGet configuration and relevant .NET/NuGet environment, with only non-sensitive facts persisted. For effective inputs that cannot be observed reliably, fall back to SDK evaluation and diagnostics. Avoid rewriting the same lock to invalidate its own key. A config change uses the normal SDK route.
4. Start with request reuse across compile and IDE. Add per-project bounded, single-flight materialization across requests and a stable disk snapshot that can be recovered on restart. A live lease covers every consumer, including launch and export. Stage files under the existing Core IO owned directories. Atomically publish only after validation and retain old files while leased. Verify bytes before accepting or reopening untrusted content. On hot lookup read immutable leased artifacts, with an explicit freshness and integrity policy for any source still writable by another owner. Cancellation, corruption and partial outputs never publish. Bad or missing cache goes through normal SDK resolution. An unresolved new graph has a failed request, with the old running generation intact.
5. Package edits, explicit resolution, required re-materialization and the Build/CI policy run NuGet and normal auditing. Warm code edits consume a valid graph without a subprocess. CI and packaging use locked mode with a specific diagnostic for changed or unsatisfied inputs. Keep package files and paths scoped to their project and targets. Evict idle generated materializations and artifact entries by count and bytes without pruning the SDK's global cache.

## Phase 2 · Incremental compiler and immutable generation closure

- Freeze source inputs, validated asset identities, package snapshot identity, generated metadata, framework/API identity, deployment dependencies and compiler settings per request. Compiler and IDE share those facts and the same trimmed reference assemblies. Do not run source/package discovery twice to produce one request's outputs.
- Reuse Roslyn trees by verified content and options, plus bounded per-project Roslyn working state. A changed file invalidates its assembly. Reuse other artifacts through the existing Core graph and content keys. Reuse a downstream DLL across upstream implementation edits only when compared compiler-visible contract facts prove equivalence, including constants, default arguments, generic and base constraints, export visibility, friend access and generator inputs. Keep conservative dependency-key rebuilds where proof is unavailable. Publish full DLL/PDB and complete closures in both cases.
- Separate content reuse from execution identity. The same source/dependency state cannot allocate a new generation merely because a new compile ticket or cache lease was issued. Output staging owns all writers and records ordered assets by exact content identity. Hold active, candidate and a bounded last-good recovery closure. Release leases on cancellation, supersession, rollback and confirmed retirement.

## Phase 3 · Execution process and transaction

1. Establish an Editor-owned private same-user channel with a launch identity and an exact build/contract handshake. Authenticate peers, limit frame sizes, pending requests and streams, and validate capability, project/world and expected generation on arrival. Reuse existing Core lifetime and event owners beneath the boundary. Shared transport mechanisms need no references to Editor Automation. Supervision has one owner and at most **two process slots** per Editor across projects, active plus candidate or retiring. Retain the slot until confirmed exit. Keep the latest superseding source ticket.
2. A staged candidate consumes one leased content identity, verifies the manifest, loads project scripts and plugins, starts Runtime services for its worlds, and presents detached catalogs and diagnostics. It receives the immutable project inputs and stage-only resources. Reject host mutations and authoritative output until the generation is published. Track native or other external resources by owner and lifetime. Never expose OS handles, raw reflection or CLR object graphs in the message schema. The process boundary provides deterministic lifetime reclamation for contained code and resources. Security against arbitrary privileged code requires OS policy and is outside this guarantee.
3. Stage compatible state through owner-supplied serialization contexts, stable IDs and neutral bytes. Editor owns documents, history and edit-world reconciliation. Runtime owns simulated worlds, clock, seeded randomness and gameplay state. Use the existing reference recovery transaction for Missing. Maintain a bounded journal from the staged snapshot while the old worlds advance. Candidate validation and expensive copying occur before admission. At the safe point, apply the final bounded state difference and atomically transfer authority. If a candidate cannot catch up, keep the old generation and report preparation failure. Threads, runtime stacks, arbitrary statics, P/Invoke state and delegates are generation-local. State that must survive is declared explicitly.
4. Activate hosts, registries, resource routes, views and output through the existing generation participants. Every late mutation carries the old generation and is rejected after handoff. Use existing compensation before the commit point. After commit observe failures against that publication and recover from a known-good closure and the last committed detached state. Keep external transactions under the authority of their owner, with no replay of uncertain mutations.
5. Stop admission to old workers and stop their frame execution. Close generation-scoped endpoints and revoke leases. Request exit, terminate an unresponsive owned process or constrained process tree, and verify it ended before releasing the slot and artifact lease. Managed unload delays do not drive an Editor fault, and a permanently retained managed reference in an exited worker needs no GC in the Editor. Preserve reporting and admission guards for an actual failed retirement. Prove platform child process containment through supported interfaces before claiming it. Keep existing ALC rules where the host still genuinely reuses an in-process collectible generation. Do not weaken native-resource teardown, Missing or rollback requirements.
6. When normal startup cost exceeds the load budget, prewarm one clean execution process in the candidate slot. Initialize only generation-neutral Runtime dependencies there. Do not preload another project or retain compiled script instances. Record startup, handshake, assembly load, candidate initialization, state transfer, frame admission, publication and exit separately before choosing process prewarming or transport optimizations.

## Phase 4 · Replace authoring, Play and extension routes

- Keep runtime component APIs and logical script namespaces. `ScriptingApiExport` continues to expose explicit types for script compilation and IDE. Cross-owner calls use typed data contracts, never globally export all public types. Add incremental generated binding/dispatch code only after the first real capability validates the contract shape. Host and worker ship together and negotiate exact contract identities. Current serializers read one current schema. The contract protocol and persistent asset schema have separate identities.
- Framework Actions, Queries, Events, History and current receipt identities remain the public surface. Use stable references across owners, bounded snapshots with revisions for reads, batched actions for edits and generation-scoped event delivery. Persist stable IDs. Treat runtime addresses as session/world-local. Keep read-only Preview and Play undo separation. Validate virtual input focus, output generation, seeded Step/RunUntil and headless requests through the existing CLI.
- Host Editor UI from neutral panel, inspector and drawer descriptions. Execution owns the closures and action handlers. Event payloads carry scoped IDs. Migrate direct old editor objects and control factories to declarative builders or host-provided renderer capabilities. Convert contributor registrations, project-defined importers, settings and graph/tool extension points with their actual owning modules by following the explicit `ScriptingApi` exports and TypeRegistry callers. Do not store remote object delegates or use invocation of arbitrary members by name.
- Include one current project-defined Runtime component, package call, project Editor extension, asset contribution and Animation document/Play action in the vertical slice. Inspect direct reflection and resource lookup callers. Physically remove the former Editor project-script/plugin execution entry and tests that assert it once the cutover covers these callers. Preserve plugin install/export structure, content mounts and source-local asset paths through the existing plugin owner. Keep Player artifact consumers compiling against the normal target deployment.
- Propose narrow amendments to identity/reload and plugin rules in Draft #137 at cutover. Teach architecture and validation to require a process-exit proof for isolated generations and retain collectible weak-monitor proof for remaining in-process ownership. The Draft requires human review and merge. Update solution ownership, public XML and current script projections. Any required authored product documentation belongs to its own Docs repository.

## Phase 5 · Acceptance with paired measurements and a recorded workflow

Run the smallest responsible deterministic suite after each slice. Use unified validation to enumerate the affected owner closure after integration. Store first failures and their causes, SDK, host, revision, build mode, target, fixture and sample counts with evidence. Keep timings in the benchmark and functional assertions in tests.

| Evidence | Required scenario |
|---|---|
| Build unit and integration | Warm zero SDK launches with unchanged inputs, compile and IDE same graph, multiple independent graph variants, config added/edited/removed, SDK, TFM/RID, package files and lock changes, missing/bad cache, concurrent calls, cancellation, official restore diagnostics, conflicts and offline locked build. |
| Compiler tests | Type identities and IDE parity, branch-local reuse, externally visible API changes invalidating consumers, first failure-preserving paths, and no artifact publication from stale tickets. |
| Worker/Reload integration | Two-slot maximum through supersession and project switches, boot/handshake failures, maliciously oversized/invalid protocol input rejected defensively, real process fault, unresponsive worker termination with exit confirmation, old process holding strong managed references, state transfer failure, stale output/command rejection, crash recovery and successful shutdown. Verify flags on actual production host entry. |
| Editor and CLI journey | Open through the official Editor, maintain one attached CLI and its receipts across reload, run an old component and preview, change method, change field and exercise Missing recovery, reject a bad candidate after real Play, support explicit build and Undo. Revalidate real action/catalog and IPC frame boundaries. |
| Product packaging | Install or open the packaged macOS/Windows Editor in a clean environment and prove bundled execution entry, platform lifecycle and signing. Use existing Build path to produce and launch a macOS and Windows CoreCLR Player. Validate selected Browser Wasm/NativeAOT targets and closure when available. Record unexecuted targets and reasons. |
| Performance | Repeat the #130 250-script fixture, with and without cached NuGet. Sample cold n≥5, unchanged n≥20, and method-body edits n≥20 for each fixture on the same SDK/host. Prove unchanged p95 ≤100 ms to compiler result, edit p50 ≤500 ms to published DLL/PDB, no-op no launch, and warm zero SDK children through IDE. Report p50/p95 from save/start to first new executed frame, and measure actual dispatch/switch intervals separately. Target a 16.7 ms safe-point budget on the measured 60 Hz fixture. Record stage breakdown, direct subprocess counts and trace methodology. |
| Bounded resources | Inject failed candidates and persistent managed references in a repeated 1,000-generation churn probe. Record actual PIDs/process slots, exit latencies, memory high-water, generated disk bytes, live leases and cache eviction. Separately measure representative world rendering/preview frame times and IPC volume so the process architecture does not hide a frame regression. Report the tested bounds. |

Record two short, annotated product workflows with the real Editor. First, keep CLI attached while playing a script, save a code change and watch new behavior in the same Editor. Demonstrate a bad compile retaining old code and a successful repair. Second, open a cached NuGet project, show a no-op and a dependency change, then use the ordinary build to launch its packaged Player. Pair the recordings with machine-readable timing and lifecycle evidence. A video does not substitute for process and package invariants.

## Execution ledger

- [x] Owner boundaries, user-visible contracts and removal targets agreed.
- [ ] Package and IDE snapshot slice plus focused measurements.
- [ ] Production execution and generation transaction slice.
- [ ] Play/Preview, CLI and authoring extension cutover with old routes removed.
- [ ] Platform packaging, actual-use recording, paired performance and resource acceptance.
- [ ] Reconcile attached Draft with exact verification and remaining gaps.
