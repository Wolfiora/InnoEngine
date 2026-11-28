# Editor actions and plugin capabilities

## Scope and status

The approved [implementation plan](../plans/EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md) is in progress on `feat/extend-plugin-contracts`, preserving `e5c783ba`. This record separates implemented foundations from outstanding product acceptance. It does not close issues #63, #65, #66, #72, #73 or #74.

## Committed input identities

| Input | Behavior and matching evidence |
| --- | --- |
| `2be7e9e8` | Editor source, tests and benchmarks moved to their own roots. SDK ownership evaluated 275 projects. Affected-source checks covered 940 sources; Interactions passed 48 tests and selected architecture tooling passed 57 cases. |
| `f935a5da` | Inspection metadata separated from ImGui drawing. Three metadata contracts, six Windows native inspection cases and the Inspector consumer build passed. Project ownership evaluated 277 projects; 20 boundary cases passed. |
| `7becf784` | Shared project/headless hosting separated from desktop hosting. Three shared-host contracts, 11 desktop startup contracts and 23 reference-boundary cases passed. Desktop compilation had no warnings; SDK ownership evaluated 279 projects. |
| `28564258` | Dependent composite history replay validates protocols before execution, resolves each dependent step at replay time, and preserves compensation/fault ownership. Interactions passed 55 cases, Editor Core 71, Settings 13, Graph 10 and Features 14. |
| `b418c480` | Typed action outcomes, neutral result identities, explicit failure propagation, ambiguity rejection, owner-thread validation and stale-target checks. Editor Core passed 79 cases, Features 14 and Scripting 70. The Scripting suite took 7 minutes 24 seconds. The source review covered 101 affected files. |
| `f6aa432e` | Existing catalog descriptions, explicit neutral requests, Core Serialization argument capture, stale/foreign identity rejection and in-flight generation protection. Editor runtime passed 75 cases, shared hosting six, and the formal scripted action replacement/failure/retirement case passed. Source review covered 21 affected files. |
| `32867d3c` | Shared Scene actions, explicit captured selection, structured arguments and metadata-validated property assignment. Shared hosting 14, Editor runtime 75, native panel workflows four, desktop compile and 279-project SDK evaluation passed; final source review covered 55 files. |
| `00153da5` | Independent menu/shortcut/toolbar declarations; shared built-in actions. Editor runtime 75, shared hosting nine, formal scripted lifecycle and 56-file source review passed. |
| `77b1ba62` | Immutable common authoring queries, Core diagnostic snapshots and host-owned action diagnostics. Editor runtime passed 75 cases, shared hosting nine, Core diagnostics 12, and the formal scripted action/query lifecycle case passed. Source review covered 18 affected files. |

The following query changes add owner-thread selection, history, document and diagnostic snapshots through the existing interaction owner. Matching checks passed: 75 Editor runtime cases, nine shared-host cases, 12 Core diagnostic cases and the formal scripted action lifecycle case with injected `IEditorQueries`. Source review covered 18 changed files. Logs use the `inno-editor-queries-` prefix in the executing user's temporary directory. These checks do not certify the remaining scene/property query surface or automation transport.

The unified migration plan is retained under `artifacts/validation/runs/editor-authoring/move`. Local detailed action logs are `inno-editor-action-core-final.log`, `inno-editor-action-features-final.log`, `inno-editor-action-scripting-final.log` and `inno-editor-action-source-final.log` under the executing user's temporary directory. These logs correspond to `b418c480`, not later request/catalog changes.

## Failure and retry history

- The dependent creation/component/property regression failed before the history correction. Its corrected test and the existing compensation, Missing, Prefab and non-LIFO contracts passed afterwards.
- Initial history payload validation rejected an existing padded spill fixture. Validation was corrected to accept that established payload contract; the original assertions were retained.
- Typed action consumer compilation identified the remaining boolean use in asset opening. The caller now propagates a typed result and preserves explicit unsupported-opener dispatch.
- The first ambiguity fixture duplicated an exact registration, which was correctly rejected during discovery. The fixture was corrected to use two different interface targets that become equally applicable for one concrete value. The routing test then passed without weakening duplicate-registration validation.
- Affected-source reviews identified formatting and XML errors introduced by the signature migration. They were corrected and the matching review passed. Repository-wide pre-existing style findings remain separate from this affected-source evidence.
- The initial document snapshot fixture attempted to assign through a read-only dictionary. It now uses the existing `SetViewParameter` contract; snapshot independence, pagination and provider retirement passed. The action diagnostic fixture verifies that another ambient host cannot redirect the originating host's errors.
- Independent presentation declarations initially used a static class, which the existing concrete-type query correctly excludes. The declaration is now a concrete metadata carrier, discovered without instantiation. The original keyboard policy/shortcut assertion passed after the correction; discovery semantics were not broadened.

## Independent presentation bindings

Menu, shortcut and toolbar declarations explicitly identify an action and are collected by the existing extension catalog, independently of its implementation class. All 45 declaration callers use the new required contract; no implicit-action constructor remains. Undeclared action references reject candidate discovery. Undo, Redo, selection and panel toggling now live in Interactions; Workbench owns its menu/shortcut declarations. Managed headless tests invoke Undo/Redo through explicit action requests without loading Workbench. Matching evidence: 75 Editor runtime cases, nine shared-host cases, the formal script lifecycle with an independently declared menu, and source review covering 56 files. Logs use the `inno-editor-bindings-` prefix. Full presentation-state separation and feature-action migration remain outstanding.

## Scene actions and explicit selection

Thirteen existing scene operations moved from panels into the Scene feature, with presentation bindings remaining in their panels. Scene property assignments carry copied encoded values, resolve only declared editable properties, validate their exact type and numeric constraints, and reuse the existing scene/asset reference context. Structured action parameters use Core metadata construction and property restoration. The new headless workflow creates an object and component, assigns a number and object reference, and restores the same identities and reference after one Undo/Redo. Corrupt assignments roll back the complete batch. Queued multi-selection operations keep their original targets; a missing secondary target rejects the entire request. The completion event contains neutral results, distinguishes presentation requests and diagnoses observer failure independently of completed edits.

Matching evidence: 14 shared-host cases; 75 Editor runtime cases; four existing real ImGui large-panel workflows (hierarchy, list, grid, tree); desktop hosting compilation with zero warnings; SDK ownership for 279/279 projects; affected-source architecture/style/XML review. Native selection explicitly chose product `editor`, target `windows-x64`, and the retained matched dependency manifest. Logs use `inno-editor-scene-actions-` and `inno-editor-scene-feedback-` in the executing user's temporary directory. Native success proves the tested workflows, not the complete UI or final product matrix.

First failures remain preserved: structured arguments initially used the scalar converter path; the corrected path uses registered property metadata. The read-only fixture initially omitted the Editor annotation compilation symbol; it now declares `INNO_EDITOR`. Initial completion-event compilation lacked an XML parameter tag; this was added. Source reviews caught formatting errors, subsequently corrected. The first desktop compile omitted `InnoBindingProductId`; retry explicitly selected `editor`, without bypassing native dependency validation.

## Presentation-free rename actions

`EditorPresentationAction`, `Present()` routing and action presentation-loss callbacks have been removed, with no compatibility implementation. Hierarchy and File Browser own their text input state and their Core Event subscriptions. Explicit `rename-input` presentation commands request an input field; the domain rename actions accept a supplied name and execute without a panel. Asset renaming now belongs to the Assets feature and uses its existing validation and history. Operation routing revalidates targets and availability after owners finish pending edits.

Matching evidence: 76 Editor runtime cases, including target retirement during preparation; 15 shared-host cases, including asset rename validation and Undo/Redo without browser presentation; eight real ImGui workflows across hierarchy/list/grid/tree, each committing by Enter or by changing selection; affected-source review of 25 files. The first native run passed all four Enter workflows but failed all four selection-change workflows. The text adapter copied the native buffer only when EnterReturnsTrue reported submission. It now also captures IsItemEdited, preserving the submission signal while keeping the managed input state current. All eight workflows then passed. Logs use `inno-editor-rename-` and retain that first failure.

The old generic active-action lifecycle still requires replacement by client-owned continuous operation handles; removing presentation does not claim that this remaining ownership work is complete.

## Deferred argument ownership

Queued UI actions now capture arguments through the same Core Serialization encoding and decoding as explicit requests. The queue retains copied bytes, declaration identity, generation and target references; it no longer weakly borrows an argument that a caller can mutate or collect. Decoding occurs against the current matching declaration on the owner thread. Sixteen shared-host cases and 76 Editor runtime cases passed; the new regression queues a property assignment, corrupts and changes the caller's original argument, then proves the originally captured value and its Undo. Affected-source review passed for seven files. Logs use `inno-editor-queued-arguments-`. This is the existing UI queue, not the still-pending automation request deduplication and client lifetime protocol.

## Shared asset actions

Creation, folder creation, movement, deletion and asset opening now belong to Assets rather than File Browser. Scene and prefab open implementations belong to Scene. Parameters specify the destination and template; multi-target requests no longer borrow ambient selection. File Browser owns its menu bindings, selection and rename feedback, and requests the shared panel-opening action for newly created assets. AssetEditingModule obtains context from its owning attached module rather than accepting an arbitrary caller context.

Matching evidence: 18 shared-host cases before parameter-schema additions; all 14 Features cases; eight actual ImGui large-panel workflows; 76 Editor runtime cases, including panel opening through the action entry point. The later 20-case shared-host run includes the same asset contracts plus parameter-schema tests. Logs use `inno-editor-asset-actions-`, `inno-editor-asset-schema-runtime` and `inno-editor-parameter-schema-host`. Affected-source review passed for the asset changes; subsequent combined review found formatting in new schema files only. Source-style first failures and corrected results are preserved. Tests prove shared operations and existing tested presentation flows, not the complete UI mutation migration or CLI process protocol.

## Narrow action context and document presentation

Public action context exposes only callback targets, parameters, routing area, cancellation and the shared history contract. Complete Editor/Interactions and the protected active Editor context are removed without forwarding APIs. Scene load/instantiate actions are feature-owned. Asset opening routes by asset identity; specialized implementations do not accept an independently supplied path. Shader actions return their document identities, and the panel queues selection/focus/rename feedback only for presentation requests. Save/reload return document failure instead of discarding it. Scene Save uses the asset-relative project root.

Matching evidence: 21 shared-host cases, including create/rename/save/close/reopen; 76 Editor runtime cases; 15 native Shader document cases; the formal scripted action installation/update/rejection/collection case with a retained structural parameter descriptor; and source review of 24 changed files. Logs use `inno-editor-narrow-context-`. These are targeted contracts, not complete Shader presentation decoupling or final product acceptance.

First failures were retained. The new scene test initially assumed asset instantiation preserves runtime identities; the existing GameScene converter intentionally creates fresh identities when reading a source asset. The corrected test explicitly verifies fresh identity, restored contents and stale-reference invalidation; History identity restoration remains separately covered. The Shader fixture does not compose PluginEnvironment or AssetEditingModule, so its specialized action test uses a loaded ShaderAsset; the shared-host scene test exercises the AssetFileEntry dispatch. Its Tick helper also forcibly opens the panel for drawing, so visibility assertions now run after the real runtime update and before drawing. The final native test proves API opening leaves selection/panel state unchanged, while presentation execution selects and opens the panel.

## Outstanding acceptance

Parameter-shape evidence: 20 shared-host cases and 76 Editor runtime cases pass on the schema inputs. Tests cover recursive declarations, sequence elements, nullable values, stable TypeRef shape, persistent visibility, absence of argument construction, and readability after host disposal. Schemas use registered Core metadata and contain no Type, constructor, accessor or plugin object. The combined affected-source review passes for 39 files after correcting formatting; logs use `inno-editor-parameter-schema-` and `inno-editor-asset-schema-runtime`. This describes parameters only; it does not claim that the future automation transport can yet decode a structured request.

Request/catalog/query implementation is underway. Continuous-operation ownership, all presentation-to-action migrations, standalone and attached CLI process workflows, formal product parity and the six issue contracts remain incomplete. Source checks and managed headless contracts do not certify desktop interaction, macOS, static Player execution, actual IME/gamepad devices or formal plugin installation. Final source/API/projection checks and the planner-selected product matrix must use the completed implementation's inputs.

Authored product documentation remains owned by the explicit InnoEngine.Docs checkout and has not yet been updated for this change. No site publication or issue closure is claimed.
