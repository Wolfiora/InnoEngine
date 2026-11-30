# Editor actions and plugin capabilities: continuation handoff

## 1. Authority and stopping point

This handoff reconciles the approved twelve-stage plan with the implementation on `feat/extend-plugin-contracts` as of 2026-11-29. Read it with [the implementation ledger](EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md) and [the acceptance ledger](../acceptance/EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md). Earlier checkpoint paragraphs describe their original inputs; later checkpoints supersede their unfinished-work lists.

The user's latest instruction changes the current stopping condition: finish the active Player compilation-input preflight, commit it to this branch, and hand off the rest. Do not mistake this checkpoint for completion of the original plan. The user explicitly paused Docs. Preserve its existing uncommitted work; do not edit, validate, commit or publish Docs until that work is resumed.

Continue on the existing branch. Preserve `e5c783ba` and subsequent commits. The eventual engine delivery remains one PR to `master`; the latest checkpoint request asks for a local commit, not a new branch or a claim of a completed PR. Commit and PR subjects must be English `type(scope): description`. Do not close #63, #65, #66, #72, #73 or #74 on the strength of this handoff alone.

The previously reported estimate was approximately 65% excluding Docs, weighting implementation and acceptance. It is an estimate, not a measurable acceptance score. The remaining work includes substantial architecture and product integration, not merely more test runs.

## 2. Non-negotiable design decisions

- Core IO, Events, Identity, Serialization, the existing extension catalog, History and SceneEdits remain the owners. Do not create another command bus, action registry, history stack, identity table or snapshot manager.
- Runtime and domain services must not reference Editor actions, panels, automation or transport. Shared authoring hosting must not load ImGui or create a hidden desktop window.
- Features own edits and compensation. Presentation reads state, constructs detached proposals and submits actions. Editing detached candidates is valid; directly mutating live domain state is not. A text search for `SetValue` does not distinguish these cases.
- All shared requests execute on their owning workspace thread. Targets carry explicit owner identity. Never resolve a stale target by matching its display name.
- Client-owned continuous edits use the existing history transaction and retire before plugin/domain services. Preserve failure, rollback, retry and fault ownership.
- Public metadata and retained results are neutral values; they must not retain collectible plugin types, delegates, exceptions or instances.
- Do not reintroduce removed compatibility APIs, `EditorPresentationAction`, action `Present()`, public subsystem activators, `RuntimeSubsystemRegistration`, or the global `requiredCapabilities` string table.
- Earlier subsystem work in `e5c783ba` uses the Core dependency graph and the shared attributed RuntimeSubsystem/OnActivate authoring model. Do not redesign that completed foundation while finishing Editor work.
- Public/external protected contracts require English XML. Script exports belong in each owner's `Properties/ScriptingApi.cs`; host-only compiler input contracts are not automatically script APIs.
- Source, XML, active documentation and AI workflow guidance are English. Use repository naming, explicit usings, member ordering and multiline parameter rules. No test-only production visibility or reflection bypasses.

## 3. Current source architecture

```text
src/
  editor/
    contracts/Inno.Editor.Annotations/
    framework/
      Inno.Editor.Core/
      Inno.Editor.Interactions/{Actions,Discovery,Runtime,History,Selection,Documents}/
      Inno.Editor.Diagnostics/
      Inno.Editor.Graph/
      Inno.Editor.Inspection/
      Inno.Editor.Settings/
    features/
      Inno.Editor.Assets/
      Inno.Editor.Audio/
      Inno.Editor.Exporting/
      Inno.Editor.PlayMode/Previews/
      Inno.Editor.Rendering/
      Inno.Editor.Scene/{Actions,Documents}/
      Inno.Editor.Scripting/
      Inno.Editor.Shaders/
    automation/Inno.Editor.Automation/{Protocol,Sessions,Transport}/
    presentation/
      Inno.Editor.ImGui/
      Inno.Editor.Assets.ImGui/
      Inno.Editor.Graph.ImGui/
      Inno.Editor.Inspection.ImGui/
      Inno.Editor.Shaders.ImGui/
      Inno.Editor.Workbench/
    panels/Inno.Editor.Panel.*/
    hosting/
      Inno.Editor.Hosting/Automation/
      Inno.Editor.Hosting.Desktop/
  runtime/engine/Inno.Runtime/Hosting/
  runtime/scripting/Inno.Scripting.Compiler/Compilation/
  runtime/scripting/Inno.Scripting.Reload/
  runtime/generators/Inno.Runtime.Generators/
  foundation/core/Inno.Core.Serialization.Generators/
  composition/{default,player,shell}/
  adapters/
  services/
  content/
entry/InnoEngine.Editor.Cli/
tests/editor/{framework,features,automation,hosting,panels,presentation,fixtures}/
tests/product/fixtures/{editor-ui,plugin-contracts}/
benchmark/editor/
build/msbuild/Inno.Scripting.GeneratorContract.targets
tools/Inno.Tooling.Architecture/
```

This is an ownership map, not permission to create missing directories mechanically. Use `rg --files` to locate actual partial classes before editing. The original plan's old `src/composition/editor` links refer to the pre-migration tree. `src/adapters` is the actual adapter root; do not restore the illustrative `src/composition/adapters` path. Annotations intentionally retain Runtime assembly scope and Authoring script projection.

## 4. Reconciliation with all twelve stages

| Original stage | Implemented and recorded | Remaining before full acceptance |
| --- | --- | --- |
| 1. Move Editor | `2be7e9e8`: source, tests, benchmarks, references, ownership and active engine paths migrated; SDK graph and affected-source checks passed at that input. | Final whole-diff old-path audit. Docs path migration is paused, not completed. Preserve historical paths in historical evidence. |
| 2. Split presentation/hosting | `f935a5da`, `7becf784`: Inspection/Inspection.ImGui and shared/Desktop hosting separated; real headless owners exist. Later Material/Pipeline/Shader owners also work without preview/UI dependencies. | Final product closure and current desktop startup/parity evidence. Do not substitute `windowVisible=false` for a headless process. |
| 3. Typed actions/queries | Typed outcomes, explicit identities, neutral descriptors and parameter schemas, exact-declaration JSON decoding, scene/property/type/document/history/diagnostic queries and client ownership implemented. | `EditorActionState` still mixes execution availability with visibility/check/label. Finish presentation-state separation and its callers. Review all query/descriptor contracts against final script projection. |
| 4. Composite history, #72 | `28564258` and later action/client commits: protocol preflight, state-dependent replay, reverse Undo/forward Redo, rollback/fault ownership, same-identity object/component/property/reference restoration. Existing compensation/Missing/Prefab/non-LIFO contracts have recorded passes. | Reconcile the full requested matrix with current inputs and finish identical UI/independent CLI/attached CLI scenario comparison. Do not describe all old matrix cases as absent. |
| 5. All mutations through actions | Scene/object/component/property, transforms, assets, Material/Pipeline, Shader source/graph operations, importer settings, Editor/Project/Build settings, selection and panel visibility have substantial migrated paths. Old Present/action-active lifecycle removed. | Complete writer inventory and remaining operations; finish presentation state; implement symbol-based enforcement, not just project reference checks. Logging Clear is a confirmed direct UI write. |
| 6. CLI and live sessions | `770854b1`, `7a0e1c36`, `bcc0c936`: shared dispatch, same-user IPC, discovery, bounded replay ledger, client disconnect rollback, project write ownership, actual independent/attached processes, explicit save and persistent identity. | Same visible desktop workspace and native UI parity on final code; full original protocol/error matrix reconciliation and cross-platform transport/product evidence. |
| 7. Session snapshots, #63 | `4fa3dccf`: narrow session-owned Serialize/Deserialize, pinned Core generation, asset context, neutral candidates, cancellation and actual installed plugin reload/collection. | Real Storage persistence integration: interrupted save preserves previous file; invalid load preserves current game; independent sessions; formal inventory/task examples and persistence limits. Docs deferred. |
| 8. Isolated previews, #65 | `0fc46613`, `45dd4e8d`, `2c054172`: independent sessions/input/storage/identities, initializers, client actions/queries, rendering bridge, panel-close lifecycle, focus routing and plugin retirement. | Ordinary Play transition journey and pending cleanup; actual rendered image/audio evidence; complete failure/resource matrix. Existing rendering fixture proves contracts, not a GPU image. |
| 9. IME/gamepads, #66 | `d64d6b64`, `f53205cc`, `2c054172`: ordered neutral composition/device input, SDL translation, shared text-entry ownership, viewport focus/popup policy and independent previews. Real native virtual-device contracts have run. | Physical IME and controllers in products; two viewports/one popup/two devices; final UI preedit/caret/consumption journey and non-Windows evidence. Simulated/native virtual input is not physical hardware proof. |
| 10. Missing diagnostics, #73 | `a20e41ea`: exact candidate module/type origin, neutral Core diagnostic records, shared type-filtered queries, Inspector/automation correlation, actual installed plugin reject/repair/remove/collection. | Final whole-PR API/product integration. The focused behavior is implemented; do not rebuild a parallel diagnostic registry. |
| 11. Player consistency, #74 | Current preflight checkpoint: SDK-only framework references, explicit Player references/generator directories, fixed bytes, generator input identities and Runtime API contract checks before plugin source compilation/cache reuse. | Formal Graph `.iplugin` through Editor and actual static Windows Player build/run; selected Support Pack content/closure and default composition proof; matching product/API matrix. Preflight completion does not close #74. |
| 12. Final integration/delivery | Many owner-specific, native and real process tests exist; source/XML reviews and acceptance logs retained. | One common three-entry fixture, canonical output comparison, final symbol/reference/projection checks, planner-selected product matrix, evidence reconciliation, complete PR review/delivery. Docs remains paused. |

## 5. The preflight checkpoint being handed off

### Behavior and owners

- `Compilation/ScriptApiReferenceBuilder.cs` excludes the host framework directory from implementation references. The SDK reference pack stays authoritative. This fixes the reproduced duplicate `System.Uri`/XML framework implementation binding.
- `ScriptRuntimeDeploymentInputs` replaces the old string-only public compiler argument. All production/test callers were migrated; there is no compatibility overload.
- `build/pipeline/Inno.Build/Game/GameBuildPipeline.cs` passes the leased Support Pack's `References` and `PlayerLink/Analyzers` explicitly. The compiler does not know or search Support Pack storage layouts.
- `ScriptDeploymentReferenceResolver` reads reference bytes once, validates managed assembly identities, fingerprints the bytes and returns Roslyn image references. It inspects generator metadata without loading foreign generator code.
- The two existing registration-generator projects import `Inno.Scripting.GeneratorContract.targets`. Source content/path, target framework, language version, effective symbols, SDK and package inputs generate `Inno.ScriptingGeneratorContract` metadata. Tool behavior uses configuration-independent symbols; Debug/Release still control optimization/debugging output. Do not replace this with binary MVID equality or a manually maintained capability/version table.
- `ScriptDeploymentContractValidator` derives owners/types/member membership from the existing formal Runtime projection. It compares real source declarations to the selected Player metadata, including declaration kind, base/interface contracts, public/protected members, generic signatures, defaults and constants. Authoring-only annotations are excluded from required Player API ownership.
- Source declarations remain authoritative for init/readonly/record semantics. Comparing facade display strings directly produced false mismatches because projection generation represents some declarations differently. This does not certify all projection-generation semantics; keep final projection checks required.
- Missing, corrupt or mismatched inputs return `INNO2012`; absent/incompatible Runtime API returns `INNO2013` with owner/member details. Rejection occurs before project source compilation and before reusing cached script artifacts. No previous artifact is replaced.

### Focused tests

`tests/editor/features/Inno.Editor.Scripting.Tests/ScriptDeploymentInputTests.cs` covers missing/corrupt/wrong-contract generators, prior artifact byte preservation, missing Graph owner, changed Graph member, rejection before source generation, and use of frozen reference bytes after selected files change. Test-owned replacement assemblies are built with the same public SDK input provider as normal compilation, not host runtime implementation references.

Existing `ScriptCompilationTests` also exercises SDK framework types in Editor/Player modes, target-closure cache invalidation, generated framework references, Runtime exclusion of Editor source, and pre-canceled publication. See the acceptance ledger for final executed counts and exact log names. An affected-source review is not compiled API certification; an Inno.Build consumer build is not a static Player publication.

Final checkpoint result: 13 focused tests passed; the compiler and Inno.Build consumer builds passed; style/XML/source architecture checks passed for 11 changed C# files. Both generator owners produced equal Debug/Release input contracts. The selected 268-owner/351-check validation matrix remains outstanding beyond these focused checks, in accordance with the user's explicit stopping scope.

### What this checkpoint deliberately leaves to the next product phase

No new Player executable or Graph product fixture was published in this checkpoint. No macOS, browser, trimming or NativeAOT pass is claimed. Existing Support Packs built without the new generator metadata are expected to fail preflight; regenerate them through their existing frozen-input/lease/publication owners. Do not copy replacement DLLs into old packs to make a test pass.

## 6. Recommended next implementation sequence

### A. Finish action architecture before expensive product publication

1. Read `EditorActionState`, `EditorActionRouter`, menu/toolbar/shortcut bindings and current `IEditorActions`/`IEditorQueries` contracts. Split execution availability/reason from visibility/check/label while keeping one catalog and router. Migrate built-ins, plugin projection, clients and tests; delete the old mixed contract after callers move.
2. Verify a callable action without a menu can execute through CLI; presentation visibility must not be an authorization mechanism. Disabled actions must return the same explicit reason to UI and CLI. Preserve ambiguity and stale-target revalidation.
3. Inventory every panel/Workbench mutation by actual symbol and ownership. Start with `Inno.Editor.Panel.Logging/Console/ConsolePanel.cs`: its Clear button directly calls `m_console.Clear()`. Decide the nonvisual owner and expose the same clear operation through actions and queries. Copy/locate and Stats user operations also need review; automatic sampling and transient drawing caches are not editing commands.
4. Audit scene/Prefab/Missing restoration, hierarchy reparent/reorder, file import/reimport, graph persistent layout, Play controls, Settings and export modals. Many have already moved; inspect each write rather than repeat migration blindly. Detached Inspector/Shader candidate setters are not live writes.
5. Extend the existing tooling architecture owner with Roslyn symbol analysis. Resolve actual invocation/property-write symbols, aliases, static imports and services obtained by presentation. Check forbidden domain writes and transaction ownership. Keep legal detached proposal construction and presentation-local state legal.
6. Add positive and negative architecture fixtures, including indirect writable-service access. Existing `EditorUIBoundaryValidator` checks project dependencies; `EditorPresentationSourceValidator` checks presentation syntax/lifetime patterns. Neither currently proves all mutation routing. Do not claim CLR sandboxing.

Exit: all required operations have a feature/framework action owner; no legacy bridge; the checker catches deliberate bypasses and accepts the actual migrated tree; shared actions remain usable with no UI assemblies.

### B. Close history and three-entry behavior parity

1. Extend `tests/product/fixtures/editor-ui` and reuse `CliWorkflowTests`/shared-host/native workflows. Use the same initial project, formal plugin and logical operation sequence through actual UI, independent CLI and attachment to a visible desktop Editor.
2. Create object, add component, assign scalar and object/asset reference in one transaction. Compare normalized scene content, persistent identity relationships, history count and diagnostics. Runtime identity allocation may differ between independent sessions; compare the promised persistent identities and relationships explicitly.
3. Undo once, Redo once, save explicitly, close and reopen. Verify original persistent identities/references and one history entry. A batch without Save must not silently write the document.
4. Reconcile nested transactions, Prefab, Missing, non-LIFO rejection, child failure, compensation failure and payload release with existing History tests. Add only genuinely missing coverage. Validate generation change and wrong-client updates during continuous edits.

Exit: exact matching three-entry evidence and a complete #72 acceptance matrix, with first failures retained.

### C. Finish snapshot persistence acceptance

1. Reuse `Inno.Runtime/Hosting/SessionSnapshots.cs`, `RuntimeSession.Snapshots.cs`, `SessionSnapshotTests` and `RuntimeSnapshotPluginTests`.
2. Install a Runtime plugin that saves neutral inventory and task models through the session facade and existing Storage API. Include nested values and actual asset references.
3. Interrupt/cancel atomic save and prove the previous file is readable. Reject truncated/corrupt/missing-reference input before applying it; prove the current scene/game state continues unchanged.
4. Use two real sessions/storage scopes. Replace/unload the plugin while bytes survive, then decode using the replacement generation. Verify resources, cancellation and owner thread, without exposing SerializationRegistry to scripts.

Exit: #63 persistence and failed-load semantics proven through formal plugin and Storage, not only an in-memory byte round trip.

### D. Finish preview/Play and input product journeys

1. Reuse `EditorPreviewModule`, existing preview actions/queries, `EditorViewportInputs` and the panel visibility lifecycle. Ordinary Play already has preview admission/retirement checks; prove the complete transition with pending work before changing it.
2. Run two previews with different explicit initial states. Verify editable source scene and real saved game storage remain unchanged; failed new preview initialization preserves a healthy one.
3. Exercise panel close, CLI release/disconnect, plugin replacement, ordinary Play entry/exit and host shutdown. Assert resource release order, old handle invalidity and actual generation collection.
4. Produce real rendered output and audible/offline-verifiable audio where promised. Contract render hosts are not image/device evidence.
5. Test two viewports, popup and two physical controllers, plus real Chinese IME. Enter confirms composition without triggering gameplay/shortcuts; caret/preedit routes correctly; focus loss/cancel/disconnect releases held input; old snapshots remain readable.
6. Separate managed simulation, actual native virtual-device contracts and physical hardware results. If a machine/device is unavailable, record that exact external gap, continue other work, and leave the affected issue open.

Exit: #65/#66 acceptance reconciled per product and actual hardware, without platform branches in ordinary plugin/game APIs.

### E. Finish #74 with a formal Graph product

1. Extend the existing `.iplugin` fixture with a real Runtime Core Graph use. Keep one source for Editor and static Player; do not substitute a direct project reference or test-only injection.
2. Evaluate the actual shared product composition and selected Player closure through SDK tooling. Rendering.Shaders already references Core Graph; determine whether the final Player closure includes it. Add a shared runtime composition dependency only if the actual graph proves it missing. Avoid platform-specific repair references.
3. Prepare the matching Support Pack through `PlayerSupportPackPreparationIdentity`, frozen workspace and existing publisher. Keep its read lease for compilation and retain current native prerequisites.
4. Install/compile in the formal Editor, publish Windows static Player, execute and assert the Graph result. Keep first publication failure and previous successful output. Run a wrong generator/API Support Pack through the public build entrance and verify early diagnosis/atomic preservation.
5. Verify generated registration/tool metadata survives the product preparation route. Report CoreCLR, trimmed, NativeAOT and browser results individually; only actual artifacts/executions qualify.

Exit: same Graph plugin works in both real products; preflight and product publication agree; #74 has actual product evidence.

### F. Final reconciliation and delivery

1. Review the entire branch against `master`, not only the last checkpoint. Check original issue requirements, project directions, script exports, public/protected XML, source style, old paths and retired API names.
2. Use `validate plan` on the final whole difference. Reconcile evidence input identities before executing missing checks. Do not repeat expensive cold builds just because commits or report text changed.
3. Run required owner contracts and compiled API/projection checks, then selected products sequentially. Check actual native entry points; a VSTest run discovering zero native tests is not a pass.
4. Verify Windows/macOS combinations where available, Player closure without Editor execution/presentation, actual standalone headless closure and one visible attached Editor scenario.
5. Keep unavailable platform/device obligations explicit. Produce one PR with an issue-by-issue table: behavior, real entry, matching evidence, remaining gap. Only claim closure for fully accepted issues. Do not merge or publish releases automatically.

## 7. Evidence and source entry points

| Area | Reuse before adding work |
| --- | --- |
| Actions/history | `tests/editor/framework/Inno.Editor.Interactions.Tests/SceneHistoryTests*.cs`, `EditorHistoryTests.cs`; `tests/editor/framework/Inno.Editor.Core.Tests`; `tests/editor/hosting/Inno.Editor.Hosting.Tests/EditorHostTests*.cs` |
| Actual CLI | `tests/editor/automation/Inno.Editor.Automation.Integration.Tests/CliWorkflowTests.cs` and `.Previews.cs`; `entry/InnoEngine.Editor.Cli/Program.cs` |
| Protocol/IPC | `tests/editor/automation/Inno.Editor.Automation.Tests/AutomationTests*.cs`; `EditorAutomationRequestLedger`, client/server and dispatcher |
| Real UI controls | `tests/editor/panels/Inno.Editor.Panels.Native.Tests`; `tests/editor/features/Inno.Editor.Shaders.Native.Tests`; `tests/editor/presentation/Inno.Editor.ImGui.Native.Tests` |
| Snapshots | `tests/runtime/engine/Inno.Runtime.Tests/SessionSnapshotTests.cs`; `tests/editor/features/Inno.Editor.Scripting.Tests/RuntimeSnapshotPluginTests.cs` |
| Preview ownership | `EditorHostTests.Previews.cs`, `PreviewPluginTests.cs`, `EditorViewportInputsTests.cs`, `EditorViewportInputCaptureTests*.cs` |
| Ordered input | `tests/editor/features/Inno.Editor.Scripting.Tests/InputPluginTests.cs`; domain Input/Shell tests and backend SDL native entry |
| Missing diagnosis | `a20e41ea`; Core Diagnostics/TypeCatalog/Modules tests; Editor Core, automation diagnostics, formal Scripting activation fixture |
| Player inputs | `ScriptDeploymentInputTests.cs`, `ScriptCompilationTests.cs`; `tests/runtime/scripting/Inno.Scripting.Compiler.Tests/SdkCompilationInputsTests.cs`; generator tests and Support Pack/build tests |
| Full records | Acceptance ledger includes exact historical counts, first failures, retry reasons and log prefixes; do not treat all entries as current passes automatically. |

Recent recorded evidence includes 38 preview/routing cases, 21 Input cases, 10 Shell cases and an actual native viewport-focus case; formal preview/input plugin retirement; #73's 13 Diagnostics, 18 TypeCatalog, 32 Module, 100 Editor Core, one automation, 22 scripting/reload/preview regression cases and expanded installed-plugin failure/removal/repair/collection. These are checkpoint evidence, not final whole-PR certification. Detailed input distinctions are in the acceptance ledger.

## 8. Docs: preserved and paused

Existing authored drafts cover architecture, authoring, input, session snapshots, previews, panels, module construction and Missing correlation. They are not validated, committed, API-synchronized or published by this handoff. No site release is authorized.

When the user resumes Docs: inspect the explicit checkout and its README/rules; preserve unrelated edits; reconcile paths and final API names; provide one UI/C#/CLI example sequence; validate examples against the selected API snapshot; commit to `draft` using `type(scope): description`. Generated API export and authored Manual prose are separate responsibilities. Only a human `draft` to `main` merge publishes.

## 9. Efficient continuation checklist

1. Read this handoff and the latest acceptance entry, then inspect branch/status and active processes. Protect other worktrees and the paused Docs edits.
2. Use the repository's inno-change/inno-verify/inno-delivery workflows and `rules select` for the next actual paths. Read selected rules completely. Do not reread every historical record or rescan the whole repository at every checkpoint.
3. Start at section 6A. Validate the current snapshot before assuming a listed search result is a defect. Finish independent ownership slices with finite acceptance.
4. Use one implementer per owner. Do not spawn agents without explicit authorization under the active agent instructions.
5. Reuse stable build directories and known native selections only when their input identity still matches. Never copy stale outputs to hide missing dependencies or mutate generated/native vendor outputs.
6. Keep useful caches and first failures. Retire owned outputs through the existing lease/registry protocols. The separate local handoff appendix contains this machine's temporary paths and operating constraints; do not make them repository-wide policy.
7. Report implementation, verification, product evidence and external blockers separately. Stop only at the scope the user authorizes; this document intentionally leaves the original plan unfinished.
