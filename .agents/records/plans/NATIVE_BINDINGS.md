# Native binding migration tasks and acceptance criteria

**Approved scope · InnoEngine · baseline [35516eb114d5](https://github.com/Wolfiora/InnoEngine/tree/35516eb114d58a09e9bf4d8d7817fa8037ddd6d3) on master**

A fresh checkout must provide every binding needed to build a supported product. A developer opens the solution and builds. A maintainer changes a native interface, runs the binding tool for the affected targets, reviews the generated diff and commits the complete change.

The user approved implementation of this scope. The requirements are committed bindings, optional manual regeneration, Windows x64, Apple Silicon macOS, Browser WebAssembly and removal of legacy paths. File names for new types, command syntax and storage details below are design proposals. See the [execution record](../acceptance/NATIVE_BINDINGS.md) for actual changes, evidence and open acceptance.

# 1. Observable behavior

| Scenario | Required outcome |
| --- | --- |
| Clone, restore, index, build or publish | No BGCS analysis, generation, generator tool restore or writes to the source tree. Ordinary .NET restore, runtime marshalling code generation and native compilation may still run. |
| Open a Native component without a product | Select the registered development target for the SDK host. Display exactly one C# binding in the IDE. |
| Build the Editor on macOS with an empty cache | Use committed macOS files, prepare the matching native closure and deploy it. Report progress through MSBuild. A missing native receipt can trigger compilation. |
| Build a Browser Player on a desktop | The desktop runs the tools. Browser owns the target ABI, static import names and exports. No desktop binding can enter the player. |
| Use a prebuilt native dependency or support pack | Verify its target, product, configuration, inputs and binding identities against the selected sources before reuse. |
| Change a header or damage a generated file | Reject an affected build with the component, target, reason, path and exact maintenance command. Leave other targets untouched. |
| Regenerate deliberately | Work from declared inputs even with all generated roots absent. Publish only the requested, complete, verified sets. |
| Run an ordinary check | Validate the committed files without loading a generator. Only an explicit maintenance check or diff may generate temporary candidates. |

A cold checkout still needs the repository's .NET SDK, packages and the product's applicable native tools, workloads or matching prebuilt artifacts. A user who only builds a product never has to install or run the binding generator. Runtime packages such as `BGCS.Runtime` remain where the compiled declarations require them.

# 2. Baseline and failure mechanism

**Two paths currently create bindings.** [Directory.Build.targets](https://github.com/Wolfiora/InnoEngine/blob/35516eb114d58a09e9bf4d8d7817fa8037ddd6d3/Directory.Build.targets#L137-L214) selects `HostSource` or `TargetArtifacts` and calls a generation task. The Editor also enters product preparation through [InnoEngine.Editor.csproj](https://github.com/Wolfiora/InnoEngine/blob/35516eb114d58a09e9bf4d8d7817fa8037ddd6d3/entry/InnoEngine.Editor/InnoEngine.Editor.csproj#L60). Native preparation, verification and support packs can request generation independently. Removing one MSBuild target leaves the others active.

**The Rider incident is a logging regression case.** The observed macOS Debug build lacked a reusable development receipt. It entered native preparation and produced binding candidates. After high-volume SDL diagnostics, an MSBuild worker was waiting in a console write under `BindingHostExecution.GenerateAsync`. Its output pipe held 65,361 of 65,536 bytes. A separate .NET SDK 10.0.405 multi-node MSBuild reproduction stalled around 64 KiB without Rider or BGCS. Smaller output, one node and task logging completed in the controls. Treat the precise pipe capacity as an observation, never a portable threshold.

**The repository also has a portability problem.** The baseline tracks 25 files across five components. Each has one managed file and one native compilation description with Windows bridge files. There is no parallel committed macOS or Browser set at those paths. Some native metadata refers back to the generating machine's SDK. A reference comment describes the generator's ABI input. It cannot establish universal compatibility. SDL provides concrete checks for the width of the return from `Lround(double)` and the availability of Windows graphics functions.

**A successful launch elsewhere is plausible.** An existing target cache, fresh generation that completed, a different logging host or a validated prebuilt can produce a working Mac Editor. A screenshot proves that a particular run displayed a window. It does not establish which route was used. Resolving the specific Devin run would require its commit, host architecture, command, cache state and selection or deployment logs. That evidence is outside the acceptance of the new design.

# 3. Target and ownership model

The application binary interface (ABI) defines how compiled code passes values, lays out data and names entry points. Platform independence belongs in the engine contracts, selection logic and build orchestration. Generated files remain specific to the ABI they describe.

| Engine target ID | Integration owner | BGCS target | Managed runtime | Product contract |
| --- | --- | --- | --- | --- |
| `windows-x64` | `WindowsX64` | `windows-x64-msvc` | `dotnet.coreclr` | Editor and Player, shared libraries |
| `macos-arm64` | `MacOSArm64` | `macos-arm64-darwin` | `dotnet.coreclr` | Editor and Player, shared libraries |
| `browser-wasm` | `BrowserWasm32` | `emscripten-wasm32-emscripten` | `dotnet.mono-wasm` | Player, static linkage, LibraryImport and BrowserWasmPlugin |

Use the registered engine target ID in paths. `BrowserWasm32` is the implementation name. Do not invent a `browser-wasm32` target. This migration covers the registered products above. A Browser Editor, Intel Mac and extra CPU architectures are outside this scope.

## Ownership and dependencies

- Each backend owns one native project, one definition, its handwritten semantic adapters, common configuration, generation extensions and all committed target outputs. Keep third-party C++ details behind the adapter. Keep ABI carriers, handles, calling conventions and target-specific functions inside their native or platform owners.
- Platform integrations own ABI profiles, linkage, import names, SDK selection and platform capabilities. The standard distribution registers built-in products and their component closures. Composition accepts neutral contributions. Resolve a full request from that single registration graph.
- Toolchains read portable metadata and prepare immutable selections. Consumers depend on a data contract with no BGCS generator types. Only the maintenance path constructs BGCS profiles, analyzes headers and renders source. MSBuild tasks adapt parameters, cancellation and logging.
- Shared Foundation, Shell, runtime, build orchestration and support pack core must not switch on operating system names, RID strings, pointer size or `OperatingSystem.IsBrowser` to choose bindings. Reuse injected capabilities and Core Events. Handle platform-only features in their integration.
- Keep actual library linkage in component options. Preserve explicit marshalling and the single common `DisableRuntimeMarshalling` setting. Do not infer initialization switches from platform names. Verify parameters, returns, callbacks, ownership and release in addition to layouts.

## What gets committed

| Component ID | Owner relative to the repository root |
| --- | --- |
| `bgfx` | `backends/Bgfx/native/Inno.Native.Bgfx` |
| `sdl3` | `backends/Sdl3/native/Inno.Native.Sdl3` |
| `miniaudio` | `backends/MiniAudio/native/Inno.Native.MiniAudio` |
| `text` | `backends/Text/native/Inno.Native.Text` |
| `ui` | `backends/RmlUi/native/Inno.Native.UI` |

Expect 15 component and target pairs from the current registrations. Enumerate the actual union of product closures and reconcile any difference before publishing. A missing registration must not silently shrink the matrix. Keep the table as a review expectation. Do not copy it into a second runtime registry.

Repeat the following tree under each owner. The expanded macOS directory shows the same required layout for all three targets. Braces denote alternatives. Keep the actual file names, source languages and additional required headers or exports described by the generator.

```text
<component>/
  <project>.csproj
  Bindings/
    bindings.props
    bindgen.json
    <existing component extensions and declared inputs>
  Native/
    <handwritten adapters and native sources>
  Generated/
    windows-x64/
      binding.json
      Managed/Bindings.cs
      Native/...
    macos-arm64/
      binding.json
      Managed/
        Bindings.cs
      Native/
        compilation.json
        include/
          bgcs_inno_<library>.h
        src/
          bgcs_inno_<library>.{c,cpp}
          storage.assertions.{c,cpp}
        <other required generated inputs declared in the manifest>
    browser-wasm/
      binding.json
      Managed/Bindings.cs
      Native/...
```

**Track the complete source set.** Commit configuration, adapters, extensions, portable manifests and every managed and native source consumed by compilation, including assertions and required export metadata. Commit related definition and output changes together. Repeated bytes are acceptable when they keep each target independently verifiable. Never copy Windows output into other folders to fill the matrix.

**Keep local state out of Git.** Exclude binaries, obj, bin, CMake scratch files, local SDK and NuGet paths, host probes, absolute paths, logs, timestamps, generated selection props, deployment receipts, locks, candidate trees, analysis caches and machine fingerprints. Keep required generated source visible to Git. Remove `Generated/Bindings.cs` and `Native/Generated/**` in the same product cutover that removes their readers.

**Prove the key is sufficient.** Compare Debug and Release, product roles, macros, linkage, import names and ABI-relevant options before sharing a target set. If two supported requests for the same component and target generate different contracts, give them distinct registered variant IDs under `Generated/<target>/<variant>/` and require an exact selection everywhere. Reject conflicts until every variant is represented. Avoid variants for differences confined to native compiler optimization or local paths.

# 4. Data and selection contracts

## Portable metadata

Create one versioned `binding.json` per set. Keep `Native/compilation.json` focused on the native compiler inputs. Use the existing Core serialization and identity facilities. The following fields specify the proposed information contract. Use one authoritative value per fact and validate references across both files.

| Record | Required information | Validation |
| --- | --- | --- |
| Selection | Schema version, componentID, targetID, optional variantID, ABI target, runtime, import mode, actual linkage and library name | Match the requested registration and component options exactly. Reject unknown schemas and conflicting fields. |
| Provenance | Exact BGCS and plugin versions, stable generator source identity, normalized target profile, config, macros and repository input digests | Compute from version declarations and tracked inputs without loading generator assemblies. Record resolved generator and SDK provenance for maintenance checks. |
| Inputs | Logical roots, relative paths and content hashes for definitions, extensions, adapters, transitive headers and declared discovery rules | Include additions and removals in include search roots. Exclude generated outputs and intermediate directories from their own input closure. |
| Outputs | Ordered relative paths, roles and content digests for C#, compilation metadata, bridge sources, headers, assertions and any export files | Require exact membership. Reject omissions, duplicates, unexpected files, case collisions and modified bytes. Exclude binding.json from its own file list. |
| Native compilation | Ordered include paths, source language, defines, flags, library and export requirements, symbols and required SDK capabilities | Resolve logical roots through the selected frozen environment. Preserve order wherever compiler semantics depend on it. |

Use UTF-8, LF, stable key ordering, slash-separated paths and deterministic content hashes. Set scoped Git attributes to preserve these bytes on Windows. Reject absolute, drive-relative, network, traversal and symlink escapes, including attempts hidden by mixed separators. Resolve real paths within their declared roots. Never serialize a path relative to the checkout that climbs into an external SDK.

**Three identities serve different purposes.**

1. The source identity covers declared repository inputs, profile, generator source and package declarations, target ABI and options. Track header contents and inventory at declared discovery roots so a newly shadowing header invalidates stale inputs. Include relevant sources from resolved repository dependencies. Define deterministic inputs for each owner and avoid hashing the whole workspace.
2. The binding identity covers the canonical manifest payload and output digests, including native compilation metadata. Exclude the digest field itself. Carry this identity from selection through compilation, prebuilt metadata, packs, deployment and final managed verification.
3. The local build identity adds the actual SDK, compiler, workload, configuration, effective arguments and other native recipe inputs. Retain machine-specific evidence only under the local output owner. Reuse a binding across machines when the registered ABI requirements match. Invalidate affected local builds when the actual toolchain changes.

A source-only check verifies repository facts and declared SDK requirements without probing a foreign SDK. It cannot certify external headers or a working ABI. Native compilation validates the selected SDK contract, actual external inputs and storage assertions. Explicit regeneration checks compare against the target's controlled SDK environment. Prebuilt consumption requires matching producer metadata. Report which level was verified.

## One read path

```text
product request + platform registration + component definition
  -> exact target and component options
  -> validate committed set and freeze one product selection
     -> selected managed file -> C# compilation
     -> selected native description -> CMake or matching prebuilt
  -> compare selected identities -> deploy or package -> run

explicit maintenance request
  -> same registration + frozen generation environment
  -> analyze and render in owned staging
  -> validate and compare -> publish only for generate
```

An explicit product target has priority. A standalone project may use its registered development target only when no explicit product target was supplied. Reject unknown targets, mismatched selection props and missing product selections. Never silently try a host binding, first directory, old receipt, stale cache or implicit regeneration.

When a host tool and a game target differ, evaluate their project graphs separately. For example, a Mac authoring tool uses its Mac dependencies while the Browser Player uses `browser-wasm`. Product props live in the owning SDK intermediate directory. Only Native projects import them. A retained props file confers no read lease.

# 5. Implementation sequence and file ownership

The tasks below are work units. Record evidence against each exit condition. Develop dependent changes together on an isolated worktree. Keep release branches buildable throughout and ship the source layout, consumer switch and old-path deletion together. File paths without a prefix belong to the directory identified in the same task.

## 01 · Reconcile the rules and capture a baseline

Read [AGENTS.md](https://github.com/Wolfiora/InnoEngine/blob/35516eb114d58a09e9bf4d8d7817fa8037ddd6d3/AGENTS.md) and run the rule selector for the final changed paths, including tests, workflows and any new project boundary. Select delivery before naming a work branch or preparing delivery. Check the branch, worktree, active owners, existing leases and actual registrations. Preserve the original failure logs.

Update `.agents/rulebook/architecture.md` and `domains/build-native/hosts.md` to replace the single host file and generated target cache as source authorities. Update `domains/build-native/backend-integration.md` to describe a read-only product batch, maintenance-only BGCS and publication ownership. Check `platform-products.md` for consistency. Preserve isolation, freshness, marshalling and product ownership requirements.

**Exit** — Record all current product routes and expected sets. Submit rule changes for human merge under the repository process when authorized. A plan approval cannot merge rules or authorize a remote action. Resolve the conflict before landing dependent changes.

## 02 · Make verbose native work safe under MSBuild

Start with `build/bindings/Inno.Build.Bindings/Generation/BindingHostExecution.cs`, `Publication/BindingGenerationPublication.cs` and `Output/BindingGenerationDiagnostics.cs`. Audit `build/toolchains/Inno.Build.Toolchains/ToolchainEnvironment.cs`, `Native/NativeArtifactPublisher.cs`, `Native/ProductNativeDeployment.cs` and `backends/Bgfx/build/Inno.Build.Toolchains.Bgfx.Shaders/ShaderArtifactBuilder.cs` for equivalent writes.

Pass an operation-owned diagnostics sink through existing reporting facilities. Send bounded progress and actionable errors to the MSBuild task logger. Stream full diagnostics to owned logs. Allow console output only at the CLI boundary. Drain child stdout and stderr concurrently through completion, handle cancellation and dispose process resources through Jobs and the existing lifetime owners. Preserve the first tool error, exit code and log location. Avoid global console redirection, unbounded buffering and forced single-node builds.

**Exit** — A real multi-node task processes several pipe capacities on both streams, completes or cancels within the harness timeout, leaves no orphan, reports the original failing diagnostic and keeps the full log. Reproduce with the affected SDK where available. Verify the original Rider flow again after cutover.

## 03 · Separate target facts from executable profiles

After 01, split the following existing owner tree. Names in angle brackets stand for the three integration names in section 3.

```text
platforms/<P>/
  build/Inno.Build.<P>/
    <P>BuildModule.cs
    DevelopmentProduct.props                 desktop hosts
    SupportPacks/<P>PlayerSupportPackSource.cs
  integrations/Inno.Integration.<P>.Build/
    <P>BuildIntegration.cs
    Products/<P>NativeProducts.cs
    Bindings/<P>BindingProfile.cs            move BGCS-specific code out of normal builds
build/
  composition/Inno.Build.Composition/
    BuildDistribution.cs
    BuildPlatformContribution.cs
    NativeToolchainContribution.cs
  distributions/Inno.Build.Distribution.Standard/
    StandardBuildDistribution.cs
    StandardDevelopmentProducts.props
```

Register neutral descriptors and product options in the existing distribution. Split each platform profile into data readable by consumers and BGCS-specific construction compiled only for maintenance. Preserve platform ownership of plugins. Remove ordinary `ResolveBindingGenerator` calls and generator injection from the three integrations, modules and support sources. Keep generator construction out of composition and runtime catalogs.

**Exit** — Enumerating products, components and target data requires neither compiled bindings nor BGCS tooling. A fixture introducing another registered target needs no edit to a shared platform switch. Unregistered products fail before SDK discovery.

## 04 · Define the portable reader and validator

After 03, use the existing toolchain owner. The following tree distinguishes proposed files from current files.

```text
build/toolchains/Inno.Build.Toolchains/
  NativeBuildContext.cs
  Native/
    NativeBindingManifest.cs                 new data contract
    NativeBindingSelection.cs                new immutable selection
    NativeBindingResolver.cs                 new read and validate operation
    NativeBindingPreparation.cs
    NativeBindingCompilation.cs
    NativeBindingInputPaths.cs
    NativeBindingSourceRoot.cs
    NativeBindingSourceFile.cs
    NativeBindingIncludeDirectory.cs
    NativeBindingCMake.cs
    ProductNativePreparation.cs
    ComponentNativeProductExecutor.cs
  Cache/NativeDependencyManifest.cs
```

Implement section 4 once. Reuse existing equivalent types where suitable. Keep one definition reader for `Bindings/bindings.props`, with `InnoNativeComponentId` and `InnoBindingConfig`. Move neutral parsing out of the generator dependency graph. Replace machine-relative paths in `Generation/BindingNativeCompilation.cs` with declared logical roots for generated files, component, repository and platform SDKs. Resolve them in `NativeBindingCompilation` and `NativeBindingCMake`, validate all inputs and preserve compiler argument order.

**Exit** — A single SDL macOS set validates in two different checkout locations. Foreign ABI, stale profile, tampered bridge, injected path, duplicate output and missing manifest each fail ahead of compilation. Source validation works without the target SDK.

## 05 · Make the maintenance command self-hosting

After 03–04, inspect the evaluated restore and build closure of `entry/InnoEngine.Build/InnoEngine.Build.csproj`, `build/cli/Inno.Build.Cli/Inno.Build.Cli.csproj`, the standard distribution, every platform registration and the MSBuild task host. Remove direct and transitive generator package and project references from ordinary paths. Keep a single normal Build entry.

Break the dependency from `Inno.Adapter.UI.RmlUi.Authoring` through `Inno.Adapter.UI.RmlUi` to `Inno.Native.UI`. Under `backends/RmlUi/runtime/`, give the stable `inno.ui-language.rml` identity one backend-owned, native-free declaration shared by `RmlUiDocumentFrontend.cs`, `RmlUiDocumentImporter.cs` and `RmlUiBackend.cs`. Reference the existing UI contract directly for `UIBackendID.rmlUI`. Check other transitive consumers before removing references. Do not duplicate constants.

The proposed mechanism dispatches maintenance verbs from the Build CLI to an explicitly built maintenance library through the existing isolated task or tool hosting boundary. Load platform-specific generator plugins there. Keep all authored projects, including generator extensions and tests, in `InnoEngine.sln` as required by `projects.md`. Give generator-only package references, source items and their test dependencies a consistent explicit maintenance configuration for restore and compilation. Keep ordinary solution evaluation valid. Build the real tool and run its tests in the maintenance graph with separate intermediate paths. Verify that no required test silently disappears or passes through an empty suite. Do not add a third everyday executable, custom package resolver or runtime reflection bypass.

**Exit** — In a disposable checkout with all five generated trees absent, the public entry can show help, list the matrix, describe missing sets and start generation. A clean ordinary restore succeeds with generator packages unavailable. Inspect SDK assets and the build graph to prove both conditions.

## 06 · Replace the generation modes

After 04–05, change `build/bindings/Inno.Build.Bindings/` as follows.

- `Configuration/BindingGenerationConfiguration.cs`, `NativeBindingProfile.cs` and `BindingDefinitionReader.cs` consume the agreed definitions, selected profile and frozen SDK. Preserve exact package versions and extension discovery.
- `Generation/BindingGenerationOperation.cs`, `TargetBindingGeneration.cs`, `BindingHostFactory.cs` and `NativeBindingGenerator*.cs` implement one explicit target operation. Remove `HostBindingGeneration.cs`, host path helpers, `NativeBindingOutputMode`, `HostSource`, `TargetArtifacts` and old outputMode parameters. Keep the process host separate from the target.
- Move generator-only parts of `INativeBindingGenerator`, `NativeBindingGenerationRequest`, `NativeBindingGenerationDescriptor` and `NativeBindingGenerationResult` out of ordinary toolchain contracts. Retain only consumer facts in the neutral selection.
- `Identity/BindingInputPlanning.cs`, `NativeBindingGenerationIdentity.cs`, `BindingAnalysisCache.cs` and `Inno.Build.Bindings.csproj` separate portable inputs from local compiler, package asset and analysis-cache identities. An explicit check must be able to bypass cached rendered output.

**Exit** — Use SDL on macOS as the first complete proof. Generate into staging, validate the committed format, compile its managed declaration and bridge, and cross a real native call. Repeat in another directory and require identical tracked bytes before scaling up.

## 07 · Define the manual CLI and its failure behavior

After 05–06, update `entry/InnoEngine.Build/Program.cs`, `build/cli/Inno.Build.Cli/{BuildApplication,BuildCommandLine,BuildCommandContext}.cs` and `Commands/BindingCommand.cs`. Remove implicit target injection for binding commands. Do not default to the Editor product when enumerating Browser bindings. Keep unrelated defaults intact. The following commands describe the proposed interface after implementation.

```sh
dotnet run --project entry/InnoEngine.Build -- bindings list
dotnet run --project entry/InnoEngine.Build -- bindings validate --all-components --all-targets
dotnet run --project entry/InnoEngine.Build -- bindings generate --component sdl3 --target macos-arm64
dotnet run --project entry/InnoEngine.Build -- bindings generate --all-components --development-target
dotnet run --project entry/InnoEngine.Build -- bindings check --all-components --target windows-x64
dotnet run --project entry/InnoEngine.Build -- bindings diff --component ui --target browser-wasm
dotnet run --project entry/InnoEngine.Build -- bindings generate --all-components --target browser-wasm --force
```

| Verb | Needs generator | Permitted writes | Success |
| --- | --- | --- | --- |
| `list` | No | No tracked files | Report registered targets, components, product coverage and output paths even if sets are absent. |
| `validate` | No | No tracked files | Every requested committed set matches its portable contract. |
| `generate` | Yes | Requested generated sets only | All candidates are validated and published or confirmed byte-identical. |
| `check` | Yes | Owned temporary output only | Fresh generation matches every tracked byte and file name. |
| `diff` | Yes | Owned temporary output only | Report added, removed and changed files, relevant ABI changes and input causes. Signal drift like check. |

Require exactly one component scope and one target scope for each verb except `list`. Accept `--component` or `--all-components` and `--target`, `--development-target` or `--all-targets`. Reject missing, conflicting, duplicate or unknown selectors before work. A tools host cannot override the target. Validate all requested profiles, environment variables and SDK capabilities before creating candidates. An unsupported all-target run fails as a whole and reports which target needs another runner.

Reserve `--force` for recomputing generated candidates despite cache hits. It cannot weaken validation or overwrite unrelated edits. Detect concurrent changes against the captured starting inventory. Report output paths and per-set results. Use 0 for success, 1 for invalid requests, validation failures, drift or tool errors, and 2 for cancellation in line with the entry's current failure handling. Include a structured reason to distinguish drift from a failed tool.

**Exit** — CLI tests cover every verb, help, invalid scopes, missing SDKs, cancellation, drift and an unchanged rerun. Ordinary commands never start the generation host. The manual route can restore a missing set without compiling it first.

## 08 · Stage, verify and publish safely

After 06–07, implement publication in `build/bindings/Inno.Build.Bindings/Publication/BindingGenerationPublication.cs` using existing Core IO leases, process-owned directories, atomic file or directory operations and registry retirement. Acquire locks in stable component, target and variant order. Freeze declared inputs by copying mutable files. Recheck identities after waits, after external work and before publication.

Stage complete sets on the destination volume. Validate manifests and all files before replacing any requested set. Keep unchanged files and timestamps stable. Coordinate a batch writer with readers, retain recoverable previous sets and record transaction state outside Git. One directory rename cannot make several directories atomic. On failure restore the previous batch or mark it incomplete and refuse consumption until recovery. Readers must see one consistent snapshot or a clear error. Reclaim only owned, retired state after leases drain. Preserve unrelated work and unrecognized files.

**Exit** — Test concurrent readers, two writers, cancellation, a failed second component, interrupted replacement, unrecognized files and retry. No reader compiles a mixed set. No unrelated source is removed. A second successful run leaves a clean diff.

## 09 · Switch native preparation and cache identities

After 04 and the first staged set, replace `NativeBuildContext.WithBindingGenerator` and `RequireBindingGenerator` with the selection contract. Change `NativeBindingPreparation`, `ProductNativePreparation.FreezeAsync`, `ComponentNativeProductExecutor`, component toolchains under `backends/*/build/` and aggregate recipes to resolve a complete checked-in batch. An empty binding closure must be explicit.

In `Cache/NativeDependencyManifest.cs` remove generator-dependent input planning, including the published-input path. Include selected identities in native recipe keys, output metadata and prebuilt acquisition. Validate even on cache hits. Reject old receipts and foreign or incomplete prebuilts with a clear rebuild or reacquisition instruction. Do not regenerate bindings to repair a cache.

Keep cold CMake inputs in the existing owner’s copied tree. Resolve aggregate includes, headers, sources and arguments against that same tree. Revalidate after native locks and compilation. Warm hits avoid needless copying. Distinguish missing native outputs, which the native build may produce, from invalid binding sources, which require deliberate repair.

**Exit** — Native builds from source and matching prebuilts use the same selected digests. A changed bridge, profile, input or linkage invalidates just the dependent products. A stale prebuilt cannot be combined with fresh managed bindings.

## 10 · Replace MSBuild authoring and IDE selection

After 03–05 and 09, update the following file groups together.

```text
Directory.Build.props
Directory.Build.targets
backends/Directory.Build.{props,targets}
entry/DevelopmentHost.props
entry/InnoEngine.Editor/InnoEngine.Editor.csproj
build/msbuild/
  Inno.Build.Tasks.targets
  Inno.Development.targets
build/tasks/
  Inno.Build.Tasks/
    GenerateBindingsTask.cs                  remove
    PrepareProductNativeTask.cs
    Development/CheckDevelopmentBuildTask.cs
  Inno.Build.TaskHosting/
    MaterializeBindingsTask.cs
tests/NativeProductDeployment.targets
```

1. Remove `BuildBindingGenerator`, `ValidateBindingGenerator`, `GenerateBindings`, `CheckBindings`, `EnsureBindGenBindings`, their task registrations and all obsolete output-mode properties, target dependencies and switches. Audit imported targets and direct project references. Replace the validation role of `ValidateBindGenBindings` with read-only selection validation.
2. Resolve a validated target before constructing any generated path. Exclude `Bindings/**/*.cs` and `Generated/**/*.cs` from default Compile items in binding projects. Include exactly one selected managed file. Do not remove unrelated files by base name. Ensure indexing and actual compilation agree on import mode, symbols, linkage and marshalling.
3. For design-time and standalone use, import the registered development mapping before item evaluation. If no development mapping exists, emit an actionable unsupported-host diagnostic and include no binding. Design-time evaluation must avoid tool builds, native work and SDK probes for generation.
4. For product builds, keep `ApplyProductBindingSelection`, the native preparation and deployment path, and product-owned `NativeBindingSelection.props` under the SDK intermediate directory. Validate target and fingerprint before managed compilation and at Publish. Propagate the correct properties through direct and transitive references and keep tool, analyzer and neutral graphs isolated.
5. Update `MaterializeBindingsTask` to validate the new source owner and exact selected identity. Copy into the SDK-owned immutable compilation input under a read lease. Recheck after waits. Reuse byte-identical selections. Each actual consumer owns its own lifetime. Clean only the product’s intermediates and retired cache entries.

**Exit** — Inspect evaluated Compile items in Rider design-time, standalone MSBuild, solution builds and product graphs. Each Native project compiles exactly one correct source. Build, Rebuild, Clean and Publish leave tracked files untouched. Repeat with an empty development target, a wrong explicit target and a mismatched props file.

## 11 · Rewire deployment, support packs and Browser

After 09–10, update `build/support/Inno.Build.SupportPacks.Core/PlayerSupportPackPreparationIdentity.cs`, `FilePlayerSupportPackPreparation.cs`, `PlayerSupportPackPreparationIndex.cs` and the three platform build modules and support sources. Remove hidden generator construction. Include binding identities in pack preparation, acquisition, validation, deployment and receipt reuse.

For Browser, remove the entire generator injection chain from `BrowserWasm32BuildIntegration.cs` through `BrowserWasm32BuildModule.cs` to `SupportPacks/BrowserWasm32PlayerSupportPackSource.cs`. Preserve the selection and fingerprint guards in `platforms/BrowserWasm32/player/Inno.Player.BrowserWasm32/Inno.Player.BrowserWasm32.csproj`. Keep Emscripten, cache, Node and Python resolution tied to the selected MSBuild workload. Confirm the declared static import names `bgfxRelease`, `libSDL3`, `libminiaudio`, `libinno-text` and `libinno-ui` against actual linked exports.

For desktop, verify the matching shared libraries, runtime import names, deployed symbols and loader ownership. Preserve unchanged loaded DLLs and dylibs. A failed deployment cannot advertise runnable output. Runtime loaders use only the explicit deployment.

**Exit** — Build and consume source and prebuilt packs. Reject a pack from another target or source identity. Launch a Player on each target. Confirm Browser calls linked functions without probing desktop libraries.

## 12 · Remove generation from verification and indirect callers

After 09–11, replace the generation comparison in `build/cli/Inno.Build.Cli/NativeBindingsVerification.cs` and `Commands/NativeDependenciesCommand.cs`. Route existing verification intents to committed-source validation. Audit `support`, `editor`, `support-pack`, `shader`, clean operations, native dependency export/import, development checks, test deployment and API-reference builds. Keep their existing product responsibilities. Remove obsolete check-mode generation flags and update callers and help together.

**Exit** — Run these flows without generation tooling and inspect their graphs and logs. A read-only check detects drift in declared source inputs. Recomputing candidates occurs only under the maintenance commands or the dedicated maintenance workflow.

## 13 · Generate the complete matrix and cut over

After 08–12, generate each supported set with the appropriate target environment. Combine outputs only when the source revision, source inputs, profile and generator versions agree. Review the changed signatures, exports, layout assertions, user-visible API and licenses. Validate actual target coverage against the product union. Require fresh generation to reproduce all sets.

Replace the old paths in `.gitattributes`, especially `Native/Generated/**`. Review `.gitignore`, solution items, backend project files, packaging globs, CI path filters and active instructions. Remove old tracked sources, obsolete APIs, compatibility readers, legacy paths, aliases and unused dependencies together. Preserve historical evidence, third-party sources, legal text and unrelated working files. Version the affected local schemas and reject older data. Retire owned caches through the existing protocols.

**Exit** — A clean checkout of the proposed change contains every declared file. A search of live code and build inputs finds no old mode, automatic generator hook or host path reader. Validate both fresh and previously populated workspaces. Roll back the coordinated change as a unit if required, without a compatibility switch.

## 14 · Enforce the boundary in tooling and CI

Update `tools/Inno.Tooling.Architecture/{NativeBindingOwnershipValidator,MSBuildProjectGraphValidator,PackageDependencyBoundaryValidator}.cs`, `tools/Inno.Tooling.Validation/BackendPackageInventory.cs`, impacted planner declarations and their tests. Verify the real evaluated graph, output ownership, dependency direction, exact runtime versions, complete inventory, source hygiene, removal of old imports and correct test layers. Do not use validation exemptions or ignore patterns to conceal generated files.

| Workflow | Obligation |
| --- | --- |
| `.github/workflows/engine-ci.yml` | Check every committed set without generation. Enforce graph boundaries, rules, source hygiene and matching tests. |
| `.github/workflows/engine-platform.yml` | Run platform product validation, cold and warm paths, source and prebuilt consumption and logging regressions. Record selected identities and zero generation. |
| `.github/workflows/backend-prebuilts.yml` | Build native artifacts from committed inputs. Publish the selected identities through existing native metadata. Reject mismatched consumption. |
| Proposed `.github/workflows/binding-generation.yml` | Run read-only regeneration comparisons on explicit dispatch and on changes to binding inputs, profiles, tools or generated files. Use capable target runners and a fixed supported SDK environment. Never push fixes. |

Keep behavior in managed owners. Use workflows for routing, preparation and evidence collection. A change to common inputs reaches all affected targets. Aggregate against an independently enumerated expected set with one source revision. Fail on missing, duplicate, skipped or mismatched outcomes. A macOS runner need not install the Windows SDK to complete a Windows check on its assigned Windows runner. Keep untrusted changes away from publishing credentials.

**Exit** — A normal product job succeeds without BGCS development packages. A modified input with old generated output fails validation. A deliberately inconsistent candidate fails maintenance comparison. Dropping a target job cannot yield a complete aggregate.

## 15 · Update tests, XML and operational guidance

Change the following test owners according to observed behavior. The repository validation planner selects the actual runs. Reuse existing fixtures and cover each distinct outcome once.

| Owner under tests | Main changes |
| --- | --- |
| `build/bindings/Inno.Build.Bindings.Integration.Tests` | Adapt BindingDefinitionTests, NativeBindingProfileTests, NativeBindingGenerationTests, BindingGenerationBatchTests and BindingGenerationProcessTests for explicit scope, deterministic output, cancellation, rollback, recovery and diagnostics. |
| Same binding suite | Adapt BindingMaterializationTests and BindingSelectionLifetimeTests to verify source ownership, independent read leases and isolation across updates. |
| `build/pipeline/Inno.Build.Integration.Tests` | Adapt NativeBindingConfigurationTests, NativeBindingCompilationTests, NativeBindingSelectionBuildTests, BindingToolchainTaskTests and NuGetBindingDependencyTests. Inspect real Compile items, SDK assets, CLI behavior and zero generator use. |
| `build/pipeline/Inno.Build.ProductProfiles.Integration.Tests` | Update ProductBindingSelectionTests for product closure, neutral graphs, cross-target selection, timestamps and Publish freshness. |
| `build/toolchains/Inno.Build.Toolchains.Integration.Tests` | Update NativeBindingCompilationTests and ProductNativePreparationTests for logical roots, input drift, prebuilt identity, cache isolation and cold or warm behavior. |
| `platforms/`, `backends/` and `product/` | Exercise actual ABI calls, native CMake compilation, Editor startup, Player execution, Browser static linking and pack loading. Keep device and lifecycle checks with their real owners. |
| `tools/` | Test architecture and package inventory validators with positive and rejected layouts. Run those tools against the actual change separately. |

Update English CLI help, active repository guidance, changed API XML, examples, indexes and references. Describe the fresh checkout, manual maintenance, troubleshooting, prerequisites and failure messages. Keep product manuals in InnoEngine.Docs. Record any required external follow-up with its owner. Preserve historical records. Do not modify BindGen-CS or adjacent repositories without explicit authorization.

**Exit** — No live guidance tells ordinary developers to generate bindings. Every changed contract has an updated caller, test and applicable API documentation. Removed symbols have no live references.

## 16 · Run the full matrix and reconcile evidence

After 01–15, follow sections 6–8. Run the unified validation plan, inspect identities and prerequisites, execute applicable checks and collect evidence. Repeat checks only when their inputs or evidence require it. Preserve failures and the reason for retries. Record the first failure and continue all independent work.

**Exit** — Every required acceptance row has matching evidence. A platform without an available runner, SDK, browser or IDE remains open. Reconcile all outstanding actions before claiming the migration is complete.

# 6. Rules for implementation and review

The baseline selection covered 31 rule files. The governing files are `AGENTS.md` and `.agents/rulebook/`, including `architecture.md`, `no-legacy.md`, `projects.md`, `validation.md`, `coding.md`, all three selected `domains/build-native/` files, `csharp-style/README.md` and chapters 01–17, plus `static-ownership/README.md` and chapters 01–04. Refresh the selection for changed paths and work tags. This checklist highlights high-risk requirements.

- **Ownership.** Reuse Core IO, Events, Identity, Serialization, Diagnostics and Jobs. Keep mutable state, cancellation, handles, caches and leases with their declared owners. Apply static ownership checks including R02. Reserve `Manager` for a sealed singleton with a declared lifetime. Add no parallel managers, process-wide switches, test backdoors or hidden fallback.
- **C# names.** Use PascalCase for types and verb-led methods, `I` for interfaces, `T` for type parameters, camelCase for properties, events, parameters and locals, `m_` for private or protected instance fields, `s_` for private mutable static fields and UPPER_SNAKE for constants and static readonly fields. Use `targetID`, `GetTargetID`, `IO`, `UI`, `Json` and `Sdl`. Preserve exact external names at their boundary.
- **C# layout.** Use UTF-8 without BOM, LF, one final newline, four spaces, a 120-column goal and a 140-column limit. Follow file-scoped assembly namespaces, explicit usings, member order, type inference limits, initializers and brace rules. Expand declarations with two or more parameters, one per line, and use `) {` on a multiline body. Keep code comments in English and explain actual constraints.
- **Execution.** Use `Async` for Task or ValueTask methods under the naming rules, keep cancellation last and use `ConfigureAwait(false)` in applicable libraries. Preserve useful exceptions and deterministic cleanup. xUnit tests use PascalCase behavior sentences without an Async suffix.
- **Projects.** Keep solution membership complete. Use two spaces and LF in MSBuild XML, clear responsibility groups, forward-slash relative references and valid evaluation order. Preserve SDK defaults, caller-selected ArtifactsPath and distinct product output identities. Use ordinary PackageReference and SDK restore, one exact BGCS version and no dependency lockfiles.
- **API and docs.** Maintain complete expanded English XML for exposed public and applicable protected declarations. Treat CS1572, CS1573 and CS1591 as errors in XML-emitting projects. Check actual engine API scope under `src/` and `build/` excluding tests and fixtures. Verify real script projections where affected. Keep API export separate from product acceptance. Engine master exports to Docs draft. Only a human release merge publishes the site.
- **Testing and hygiene.** Keep generated output machine-produced and third-party sources intact. Do not weaken tests, grant production visibility to tests, use reflection bypasses or silently skip an environment. Layer test projects by actual dependencies. Keep independent managed builds in distinct SDK output roots and logs separate from reusable caches.

# 7. Acceptance matrix

Each ID is an open obligation until executed on the proposed implementation. Run Debug and Release where supported. Exercise the actual supported product and SDK combinations, including the default Rider Debug experience. Do not infer one platform's result from another.

| ID | Test | Evidence required to pass |
| --- | --- | --- |
| A01 | Fresh checkout with empty local artifacts and unavailable generator packages | Restore and build the ordinary solution, individual Native projects and product entry points. Capture evaluated package graphs, task traces and a clean Git diff. No generator analysis, process, package dependency or output write. |
| A02 | Windows x64 desktop | Open Rider and Visual Studio. Check navigation and the sole selected file. Build, Rebuild, Publish and launch the Editor. Open a project, render a frame, process input, run a Player and close cleanly. Verify loaded Windows binaries. |
| A03 | macOS arm64 desktop | Open Rider on Apple Silicon. Start with no development receipt. Run the original Editor build at normal parallelism and a CLI multi-node build. Launch, open a project, exercise input and rendering, run a Player and close. Verify arm64 dylibs and macOS declaration paths. |
| A04 | Browser Player | Build from supported desktop hosts with the selected workload. Test source and prebuilt support packs. Serve the published output and start it in a real browser. Verify canvas frames, input, UI, text, audio after user activation, callbacks and shutdown. Capture console and network failures, import names and linked exports. |
| A05 | ABI correctness | Compile native assertions and run representative calls for every active backend. Check signed widths, pointers, layout, enum and bool marshalling, buffers, callbacks, results and lifetime. Exercise the SDL long-width difference and absence of desktop-only exports on other targets. |
| A06 | Cold, warm and cleanup behavior | Compare cold compilation with warm reuse. Repeated Build and Publish preserve unchanged source, props and deployed binary timestamps. Clean removes owned intermediates only. Check source and prebuilt paths separately. |
| A07 | Target isolation | Build desktop and Browser graphs concurrently with distinct ArtifactsPath owners. Verify product and neutral selections, tool host, configuration, library kind and bound hashes. No cross-target file or stale selection is accepted. |
| A08 | Failure behavior | Delete one file, edit a digest, add a shadow header, change a macro, substitute a Windows set on Mac, tamper with a pack, omit a profile and try an old schema. Each failure must identify the affected input, provide a valid remedy and avoid automatic writes or misleading success. |
| A09 | Determinism | Generate twice from identical inputs in different absolute directories using each controlled target environment. Compare file lists, bytes and identities. Check Git line endings, stable output times and absence of developer-specific paths. |
| A10 | Recovery | Remove all generated directories in an isolated checkout. Run list and generate via the public CLI. Restore all pairs on capable runners. Confirm ordinary builds then pass without a generator. Check single-component repair leaves other targets unchanged. |
| A11 | Logging and concurrency | Exercise MSBuild `/m:6` and normal IDE parallelism with high-volume stdout and stderr, failures and cancellation. Verify bounded completion, preserved diagnostics, no blocked node, no orphaned process and no serialization workaround. |
| A12 | Atomicity and ownership | Inject a failed batch, kill a writer in owned staging, change a source during waits and hold a reader during replacement. Recover or fail explicitly. Confirm no mixed input, leaked lease, unrelated deletion or reuse of invalid evidence. |
| A13 | Architecture, CI and guidance | Pass affected graph, package, naming, XML, API, test planner and source checks. Prove the standard route consumes committed bindings and the maintenance route catches a reproducible diff. Demonstrate the new-target registration boundary with real callers. |

A screenshot may support a launch result. Pair it with the revision, target, selected binding identities, executed commands, native artifact provenance and observed behavior. An Editor window alone cannot certify Player execution, Browser support or a cold build.

# 8. Review and handoff

Use the repository’s Build `validate plan`, `validate run`, `validate full` and `validate evidence` workflows according to their actual impact and environment requirements. Review the selected owners, dependencies, exclusions, prerequisite artifacts and missing tests before execution. Report tests of the tooling separately from the checks it performs.

For each task and acceptance ID record status, source revision and relevant working changes, environment, target, product, configuration, binding and artifact digests, executed command, outcome and evidence location. Record failure causes, fixes, unexecuted work, external dependencies, owner and next action in the existing acceptance records. Keep large logs, binlogs, screenshots and raw reports with their artifact owners.

**Review decision.** The user approved the complete plan. Implementation is on `refactor/committed-native-bindings`. Rulebook changes remain proposals pending human review and merge. The [execution record](../acceptance/NATIVE_BINDINGS.md) distinguishes completed checks from release requirements.
