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

## Client-owned reversible edits

The public client protocol supports BeginEdit, Update, Commit, Cancel and operation lookup through the existing action catalog and history. Transaction participation is explicit and described in neutral action metadata. Ordinary calls and foreign clients cannot write into a pending operation. A failed child rolls back earlier updates; a completed operation's identity cannot be reused. Client disposal and generation/host retirement roll back before service destruction. Blocked rollback retains owners and prevents shutdown until retry. Nested callback updates and completion are rejected.

Matching evidence: 26 shared-host cases cover one-entry scene/object/component/property/reference Undo/Redo, foreign ownership, readable history snapshots, cancellation, invalid actions, save rejection, disconnect and host retirement. Editor runtime cases exercise generation cancellation, blocked rollback/retry and reentrant completion/update. The formal script lifecycle keeps an edit across a failed compilation, cancels it on successful replacement, retains neutral metadata and confirms old assembly collection. Logs use `inno-editor-client-` in the executing user's temporary directory; the initial source-review failure and corrected review are retained. The action-instance activation state API and all callers are removed. Full UI gesture conversion, transport disconnect tests and product-parity acceptance remain outstanding.

## Inspector header and attachment actions

Scene now owns explicit active-state, tag, layer, component-order and system-order actions. Component reset/removal validate the entire explicit selection and use the existing transaction for compensation. Inspector headers, tag/layer pickers, reset controls, batch reset/removal and attachment drag targets submit those shared actions; their former direct writes and panel-owned batch transactions are removed. Headless host acceptance passed 29 cases, including multi-target header edits, one-entry Undo/Redo, reset/removal identity restoration and system ownership without selection. The actual Windows Inspector project compiled with its declared native product selection and zero warnings/errors. Source architecture/style/XML validation passed for 18 affected files. Native clicks on these newly migrated controls remain part of final product parity; compilation is not that evidence.

The initial fixtures incorrectly attempted duplicate unique component/system types and assumed an empty Reset callback cleared values. Fixtures now use different owning objects, distinct system types and an explicit Reset implementation; production uniqueness and lifecycle contracts were preserved. Original failures and successful reruns use the `inno-editor-inspector-actions-` log prefix.

## Client-owned gestures and transform actions

EditorEditGesture and the viewport-tool gesture now use EditorActionClient, with no history-only constructor. Current operation identity reaches domain actions as a merge boundary. Owned updates and rollback do not reenter presentation preparation; ordinary operation preparation is unchanged. Generation retirement invalidates gesture handles, and UI shutdown cancels unfinished work before releasing owners. Inspector transform fields and Scene View handles submit explicit transform assignments. Scene owns world/local conversion, invalid channel rejection and history. Component/system enable toggles use dedicated lifecycle actions instead of exposing hidden serialization members.

Matching evidence: 33 shared-host cases, 78 Editor runtime cases, 19 History cases and six actual native Material editor workflows passed. Affected-source architecture/style/XML validation passed for 25 sources. The Windows Scene View compiled with the declared product and matched native manifest, with zero warnings/errors. The Windows Inspector also compiled with zero warnings/errors. Logs use `inno-editor-gesture-` in the executing user's temporary directory. Native material regressions do not prove clicks on the migrated transform controls. Generic property adapters and remaining Graph/Settings mutations still require conversion.

First failures are preserved. The transform fixture initially assumed a newly parented object's local position was zero; scene creation preserves world position, so the corrected test captures its original local value and verifies exact restoration. A generic assignment for system enabled state was correctly rejected because it is hidden; the explicit lifecycle action now handles it without relaxing inspection visibility. Source review found four formatting violations, then passed after correction.

## Detached property proposals and explicit selections

Scene property actions now validate every explicit target and decode every owner's references before publication. Optional scalar/Euler component assignment preserves all other components for every target, including the primary one. Existing domain history compensates earlier writes when a later setter fails. The Scene feature can capture a detached property candidate without recording history; canonical object references retain their ordinary scene ownership.

The Inspector edit contract accepts a candidate value rather than a mutation callback. The renderer captures a visible root lazily and shares one candidate through nested controls. Nested setters only assemble that candidate; one complete proposal reaches the feature. Scene single-selection and multi-selection adapters submit the shared property action through the current action client. The native regression uses a live setter that throws if presentation invokes it and verifies one nested proposal. Existing Material, Pipeline and Shader draft adapters now accept the value contract, but their remaining direct authoring calls still need migration to actions.

Matching evidence: all 38 shared-host cases, seven native Inspector pipeline cases and six native Material workflows passed; source architecture/style/XML review passed for 26 sources. The actual Windows Inspector consumer compiled with zero warnings/errors. The first candidate fixture lacked its required class-value converter; its first converter incorrectly reentered WriteProperties on the same object. The fixture now supplies an ordinary explicit field converter, preserving Core's class and cycle rules. Those failures and passing retries remain in `inno-editor-properties-` logs. No Core Serialization bypass or engine fallback was added.

## Explicit Material and Pipeline draft actions

Material and Pipeline edits now submit copied native source assignments through feature-owned transactional actions. Each assignment names its asset, open document and opaque draft revision. All assignments decode and validate before any draft changes. Later edits, Undo and reopen invalidate earlier requests. The source codec retains canonical asset references; editing never implicitly saves or publishes a runtime asset. Inspector controls and multi-Material controls submit these actions through their current client instead of calling Replace directly.

Eleven native workflows passed, covering explicit copied requests, stale revisions, corrupt later batch members, duplicates, client conflicts, cancellation, dirty-state recovery and existing Material/Pipeline regressions. The two Pipeline workflows then passed with the settings/reference case migrated to the actual Pipeline action. Windows Inspector compilation passed with zero warnings/errors. Source architecture/style/XML review passed for 19 changed sources. Logs use `inno-editor-draft-` and `inno-editor-pipeline-actions` in the executing user's temporary directory. Initial failures were one misspelled test enum and six style/XML findings; corrected reruns passed. Native control clicks, remaining Save/Revert paths, Shader authoring separation and final product/automation parity remain outstanding.

## Shared document actions and removal of direct draft writers

The existing document service now exposes explicit Save and reversible multi-document restoration actions. Providers explicitly declare supportsRevert and implement restoration; the old successful no-op default is removed. Save is nontransactional. Restoration uses the existing history transaction and compensates earlier providers if a later provider fails. Document preparation reuses the existing client-aware boundary, preventing reentrant UI commits during owned updates and rollback. Material/Pipeline headers, Material selection and Shader reload controls submit the shared actions.

Unused public Material/Pipeline Replace, ReplaceMany and ReplaceSettings entry points and the corresponding generic draft methods are removed. All remaining native workflow callers and the formal Editor script fixture use versioned action assignments. The rulebook's gesture requirement now matches client ownership: generation retirement and disposal cancel unfinished work rather than implicitly committing it.

Matching evidence: 39 shared-host cases, 78 Editor runtime cases and 28 native Material/Pipeline/Shader document workflows passed. The native suite was rerun after removing the direct writers and migrating its callers. The formal Editor logical-API Shader/Pipeline fixture compiled successfully using the new draft actions. Windows Inspector compilation passed with zero warnings/errors. Affected-source architecture/style/XML review passed for 22 sources. Logs use `inno-editor-document-` in the executing user's temporary directory. The first source review reported formatting violations; corrected source review passed. The final removal of one blank line is formatting-only and does not alter the executed native test behavior. These results do not establish native clicks on every migrated control, full Shader ownership separation or CLI/product parity.

## Windowless Material and Pipeline composition

The shared authoring product now includes the Material and Pipeline features. MaterialDocuments no longer depends on or exposes the preview service; its drawing adapters borrow that service directly from presentation composition. The windowless host exercises both actual document owners in one client-owned edit, verifies one Undo entry, Undo/Redo, explicit saves and the absence of loaded ImGui assemblies. Source editing does not require a successful renderer import or claim that the host can render the edited content.

All 40 shared-host cases and 13 native Material/Pipeline cases passed. Source architecture/style/XML checks passed for six changed sources. The first source review found the test-name spelling Ui instead of UI; only that identifier changed afterward. Logs use `inno-editor-headless-drafts-` in the executing user's temporary directory. Shader document ownership is still in the panel and is the next separation; this composition change does not complete headless Shader editing or the full product matrix.

## Presentation-independent Shader definitions

ShaderGraphDefinitions now owns node, source frontend, template and target registries in the Shader feature. The canvas borrows that owner instead of constructing a second set. Port and reusable-node interpretation can run in the shared host without documents, rendering devices or ImGui. Node compiler callbacks retain the existing TypeCatalog operation lease; returned ports are provider-free snapshots.

Matching evidence: all 41 shared-host cases, all 151 native Shader authoring cases and the formal Editor logical-API compilation fixture passed. Source architecture/style/XML review passed for 15 sources. Logs use `inno-editor-shader-definitions-` in the executing user's temporary directory. The shared-host suite was rerun after retaining the startup lifetime before registry construction. This does not yet move Shader document persistence or canvas mutations out of the panel; that separation remains active work.

## Shader source and canvas ownership

ShaderDocuments now owns source persistence, recovery, graph document identities, port interpretation and provider registration in the feature. ShaderEditorWorkspace contains only presentation/preview orchestration and the still-to-migrate canvas editing callers. The former ShaderEditorDocuments owner is removed. Closing or retiring a source invalidates its handle; reopened sources do not make old handles valid. Port persistence is evaluated in the feature before Save/recovery, independently of drawing. Detached inspection collections do not expose the document's caches.

Matching evidence: 43 shared-host cases passed, including windowless Shader Save, Undo/Redo, close/reopen, invalid old handles and recovery after shutdown without saving. All 151 native Shader cases passed after fixing presentation retirement between document Close and the next frame. The formal Editor logical-API fixture compiled the new source/inspection contracts. Source architecture/style/XML review passed for 52 sources. Logs use `inno-editor-shader-document-owner-` and `inno-editor-shader-owner-source-` in the executing user's temporary directory.

First failures remain available: the external-file fixture needed an explicit asset rescan; a nullable view access still used its former source field; three native close/reopen workflows exposed a stale canvas preparation callback. The fix retires closed presentation state before processing another preparation event and retains source-handle rejection. Graph controller access is currently borrowed only by engine callers and excluded from scripting; the following action conversion will replace presentation mutation access with detached candidates. This step does not complete stage 5, CLI, the six issue contracts or final product acceptance.


## Versioned Shader actions and presentation-owned edits

Shader source mutation now uses the shared shader/edit-draft action with copied graph bytes, document identity and an opaque revision. Public controller borrowing and observation are removed. Canvas properties, connections, layout and node edits build detached candidates. Drag and resize operations belong to an EditorActionClient; explicit foreign writes conflict, Escape rolls back and a presentation Save completes its own edit first. Presentation preparation pins the current catalog generation and reports cancellation or failure through the ordinary typed result. Callback reentry remains rejected.

Matching evidence: 45 shared-host cases, 81 Editor runtime cases, all 152 native Shader cases and the formal Editor logical-API compilation fixture passed. Source architecture/style/XML validation passed for 43 sources. Logs use inno-editor-shader-action- and inno-editor-shader-action-client-host in the executing user's temporary directory. The native tests verify Save during a drag, explicit request conflict and Escape cancellation. Formal compilation initially missed the Interactions namespace in its sample; the corrected sample passed. An attempted rerun selected the system SDK 9 and failed before execution; the explicit SDK 10 rerun passed. Initial formatting findings and native compilation failures remain retained.

This removes direct panel access to the Shader graph writer, but concrete node commands still have presentation selection dependencies. Moving those command contracts, source creation and lifecycle actions into feature ownership remains required, together with CLI, the six issue contracts and final product acceptance.


## Shared Shader source lifecycle actions

Shader creation, asset opening, Save and source restoration now belong to the Shader feature. Creation takes the existing explicit AssetCreationRequest and participates in shared History. The panel only binds the menu/shortcut and reacts to successful presentation results. No canvas or preview owner is needed by these actions.

All 46 shared-host cases and all 152 native Shader cases passed. Eight-source style/XML/architecture review passed. The new host flow creates a source, verifies Undo removal and Redo identity restoration, opens it through editor/open, edits, restores, undoes restoration and explicitly saves without loading ImGui. Initial fixture failures used an internal template constant and attempted graph Undo after deliberately closing its owner; the corrected sequence verifies creation Undo/Redo before opening and graph restoration while its document is live. No contract was relaxed. Logs use inno-editor-shader-lifecycle- in the executing user's temporary directory. Concrete Shader node commands and the remainder of the approved plan remain outstanding.


## Explicit Shader node and output creation

Node creation and explicit stage-output creation now run in the Shader feature. Requests carry the open document, captured revision, destination node identity, position, stage and optional output connection. Menus capture those parameters from their view; successful presentation feedback selects the returned identity. Feature execution has no canvas dependency. EditorActionResult can return copied, read-only named text values for domain identities that are not Core object references.

All 48 shared-host cases, 82 Editor runtime cases, 152 native Shader cases and the formal Editor logical-API fixture passed. Fifteen-source architecture/style/XML review passed. New host cases cover copied parameters, read-only query, Undo/Redo, rejection after Undo changes the revision, connected-node cancellation and duplicate-stage rejection. Native regressions preserve stage selection, Delete shortcuts and cut/paste behavior after moving creation. Named result values are independently copied and reject mutation. Logs use inno-editor-shader-node- in the executing user's temporary directory. Initial source formatting failures and a missing Assets namespace in output creation remain retained. Subsequent code changes were formatting/import fixes before the final matching checks.

Remaining Shader selection-based commands still require explicit parameter binding, especially keyboard shortcuts. The full CLI, six issue contracts, product parity and final Docs validation remain incomplete.


## Explicit shortcut argument capture

EditorShortcut placements can name an EditorShortcutArguments source. The existing extension catalog constructs and retires it; no second registry or editing implementation is introduced. Capture receives only a focused area and borrowed explicit targets. It runs read-only for label lookup and after presentation preparation for dispatch, with the current generation pinned. The ordinary action resolver, priority rules, diagnostics and execution path consume the supplied argument. Explicit calls do not read this presentation source. Declared shortcut order remains deterministic for labels.

All 85 Editor runtime cases and the formal Editor logical-API fixture passed. Twelve-source architecture/style/XML review passed. New cases cover parameters captured after preparation, label lookup without edits, explicit values bypassing capture, rejection of generation changes during capture, provider failure recovery, unavailable/null values, focus isolation and host-owned retirement. Initial missing Events namespace and constructor qualification findings were corrected; logs use inno-editor-shortcut-arguments-. Native keyboard regression will be rerun with the concrete Shader command migration that consumes this binding.


## Feature-owned Shader selection commands

Delete, cut, copy, paste, duplicate, disconnect, group, ungroup and format now consume explicit versioned parameters in the Shader feature. The canvas owns only argument capture, clipboard storage and presentation feedback. Group metadata and pure layout belong to the feature. Returned graph fragments and ordered inserted identities contain no plugin instances or canvas references. Paste rejects unavailable destination stages rather than silently choosing one.

All 49 shared-host cases, all 152 native Shader cases, the formal Editor logical-API fixture and 29-source style/XML review passed. The host flow verifies copied groups, copy without History, cut cancellation, paste identity restoration, invalid stages, disconnect, grouping and deletion. The first native run passed 151 and failed one test caller that omitted the now-required disconnect argument; migrating that caller to its actual menu argument produced a full pass. Initial formatting findings remain retained. Logs use inno-editor-shader-selection- in the executing user's temporary directory. Headless checks preceded final formatting-only edits; the native and formal checks compiled the final sources.

Reroute insertion, subgraph extraction and source copying still require feature migration. The remaining approved action, automation, issue, product and Docs work is not complete.


## Shader subgraph and source commands

Reroute insertion, reusable-subgraph extraction and copying an edited source to the project now run in the Shader feature. Reroute requests identify an edge and position explicitly. Collapse consumes a versioned selection and owns a nested History transaction covering asset creation and graph replacement. Presentation only captures inputs and selects returned identities. No retired panel action adapters remain.

All 50 shared-host cases and 152 native Shader cases passed. The expanded extraction cancellation case then passed against unchanged production inputs, together with the formal Editor logical-API fixture and 13-source style/XML review. The host verifies reroute Undo/Redo, stale revision rejection, one-entry extraction, source and node identity restoration, whole-client cancellation and project-copy identity restoration. Logs use inno-editor-shader-subgraphs-. Initial failures exposed a nested class parameter lacking a serialization converter and a missing domain combination transaction; the request was flattened to neutral scalar values and the existing History transaction restored around the two owned mutations. First failures remain retained. No acceptance assertion was weakened.

A subsequent caller audit found direct import-settings application still in Shader presentation. Migrate it through the Assets action owner before considering Shader mutation routing complete. Settings, neutral feature queries, automation, six issue contracts and full product/Docs acceptance remain outstanding.


## Import settings and compound Shader property controls

Asset importer edits now use assets/apply-import-settings with copied property bytes, a stable type identity and the expected sidecar fingerprint. The old public Apply writer is private; CaptureRequest and the action are the supported authoring entry. A successful settings save returns imported separately, preserving a failed import as a reversible authoring state. Shader Apply submits that action. Three compound Shader property controls now prepare one detached graph candidate instead of opening presentation-owned History transactions.

All 51 shared-host cases, all 152 native Shader cases, formal Editor projected compilation and 12-source style/XML review passed. New headless acceptance covers detached capture, failed import persistence, stale fingerprint rejection, Undo/Redo and client cancellation. Native source-settings cases now use the actual action and preserve their external-sidecar protection assertions. The formal fixture compiles the new request and capture API. Initial compilation missed an Assets namespace; the headless fixture initially queried its filesystem index before rescanning an externally written file. Both were corrected. Logs use inno-editor-import-actions-, with first failures and retries retained. Final UI compound-edit changes compiled and ran in the native suite; the formal check's exported API inputs are unchanged.

The remaining UI selection/navigation callers, Settings mutations, neutral feature queries, automation and all previously outstanding issue/product/Docs acceptance remain open.


## Settings actions and project-owned value capture

Editor and Project settings now use versioned shared actions. Project values are copied and restored through their existing Core owner's full serialization/reference context. Execution decodes all candidates before applying any override; a stale owner or revision is rejected. Runtime setting definitions work without presentation drawers. The settings window submits these actions while retaining its existing combination transaction until Build settings migration.

Fourteen Settings tests, the new headless project-settings case, four native Settings panel regressions, formal Editor projected compilation and eighteen-source style/XML review passed. The existing 51 host regressions also passed before the new case was added. Checks cover copied candidates, stale revisions, Undo/Redo, partial-candidate rejection, resets, cancellation, failed Apply draft retention and rollback faults. Logs use inno-editor-settings-actions- and inno-editor-project-settings-. Initial formatting and fixture declaration findings remain retained.

Next migrate Build settings/history from the panel and replace its combination transaction with a shared action client. The broader approved plan remains incomplete.


## Build-default feature ownership and Settings client transactions

BuildSettingsEdits and settings/apply-build now belong to Exporting. The History payload and handler moved from the panel without duplicate registration. The action validates and serializes candidates before applying through History.Execute, retaining its compensation/fault protocol. Explicit baseline bytes reject external changes. A product may supply build defaults to the windowless host; omission does not create an inferred target. The shared authoring closure includes Exporting, and value-only Build/Managed identities are explicitly projected for Editor scripts.

Settings presentation now combines Editor, Project and Build edits through EditorActionClient, with no panel-owned History transaction or BuildSettingsStore writer. Fifty-four host cases passed before replacing the build writer with History.Execute; the two affected Build cases subsequently passed against the final implementation. Four native Settings regressions, formal projected compilation and eighteen-source style/XML review passed. Logs use inno-editor-build-settings-. Source-only initial failures were two line-layout issues and were corrected. First failures are retained.

Remaining next work is selection/navigation routing, neutral queries and structured action arguments, then CLI/process and the six issue contracts. Full product and Docs acceptance remain incomplete.


## Shared selection actions

Panel and presentation selection now uses editor/select or editor/clear-selection. Toggle and visible-range helpers submit declared actions rather than directly mutating membership. Range requests contain explicit ordered targets, anchor/endpoint indices and an expected selection revision. Stale membership and retired identities reject the request. No content History entry is created; other clients cannot replace selection during an owned pending edit.

Eighty-five Editor runtime cases, two new windowless request cases, 183 selected native panel workflow cases, all 152 native Shader cases, formal Editor projection and twenty-source style/XML review passed. The first runtime run exposed that a targetless argument context deliberately discards targets; the range action now declares its IdentityObject target contract. Two documentation-order findings were corrected. Logs use inno-editor-selection-actions-, retaining initial failures.

Source settings, selection and core editing actions are further along; remaining navigation/presentation state, neutral feature queries, structured JSON arguments, CLI, issue contracts and final product/Docs verification still remain.

## Structured action arguments

EditorActionRequest accepts bounded JSON values alongside Core binary arguments. The existing router resolves the exact current declaration and identities before decoding through Core metadata; it then uses ordinary Core serialization and the same query, execution and History path. Unknown/repeated fields, incompatible values, output-only fields, arbitrary type activation, oversized/deep inputs and stale generations are rejected. Binary arrays have an explicit Base64 descriptor. Nested converter generation preserves nullable member and collection-element annotations.

All 72 shared-host cases, 11 serialization generator cases, formal Editor projected compilation and eleven-source style/XML review passed. Host cases include nested maps, binary values, flags, stable type references, cancellation and unchanged History after refusal. Initial missing fixture converter and nullable generation warnings were corrected; no warning was suppressed. Formatting-only findings were corrected without changing behavior. Logs use inno-editor-json-arguments- and inno-editor-json-generator in the executing user's temporary directory; first failures are retained.

Neutral feature queries, CLI process/attachment workflows, remaining presentation state writers, all six issue contracts and final product/Docs acceptance remain unfinished.
## Neutral scene and type discovery

SceneQueries owns paged scene, hierarchy, component, system and concrete declaration discovery. It pins the existing type generation, validates the owner thread and exact session-scoped runtime/persistent identity, and returns only immutable values. Missing scene elements retain their original type identity. Queries neither instantiate declarations nor modify selection or History.

Two new headless scenarios, formal Editor projected compilation and seven-source style/XML review passed. The scenarios drive creation and component addition using queried identities, verify pagination and snapshot retention, and reject foreign, mismatched, retired, wrong-kind and wrong-thread access. Initial failures were a local-name collision and a test creating/disposal of nested hosts outside their proper execution-scope order; the fixture now observes the actual owner and reverse disposal order. Logs use inno-editor-scene-queries-, retaining failures. Property discovery and structured property assignment are the next increment; the full approved plan remains unfinished.
## Structured scene properties

Scene property queries now expose Inspection editability/ranges, neutral value contracts and bounded JSON. Hidden members are omitted and unsupported/cyclic captures report a per-property reason. The action argument codec and domain queries share EditorValueCodec and Core metadata; scene/asset reference tokens resolve only through their owner. ScenePropertyAssignment accepts exactly one Core binary or JSON representation. JSON candidates pass through the ordinary scene reference serialization before the existing History change applies them.

The 80-case host suite passed before adding the asset/cycle scenario. The expanded run passed those 80 cases but its new fixture attempted to load an uncompiled material. The fixture was changed to a real imported text asset, which exercises canonical reference ownership without requiring a rendering compiler; that case then passed. Formal Editor projection and seventeen-source style/XML review passed on the final inputs. Checks cover one-entry create/add/property Undo/Redo with original identities, nested references, stale/cross-scene rejection, client rollback after invalid values, readonly metadata, hidden values, cycles, canonical asset restore and exponent-form decimal input. The wrong-thread test uses an explicit worker thread so owner-thread lifetime is preserved without blocking an async test context. Logs use inno-editor-property-queries-, retaining failures.

Real automation processes and desktop attachment are next. Remaining UI state migration, six issue contracts, architecture enforcement and final product/Docs acceptance remain open.
## Shared automation protocol dispatch

Inno.Editor.Automation now defines generated neutral JSON messages and maps admitted requests to existing action clients and read-only queries. No reflection-based object or method protocol is used. Session/version/request fields are checked; duplicate, unknown, null and oversized JSON fields are rejected. Batches preflight all action declarations for reversible participation before beginning History, bind explicit prior result identities and compensate invalid later requests. Disposing a dispatcher cancels its unfinished edit; competing clients can read but cannot write into it. Transport-level request replay handling is explicitly still pending.

Five Automation contract tests, 26 architecture boundary cases and eleven-source style/XML review passed. The new project/test owners are in the solution and architecture classification; Automation cannot depend on presentation or hosting, and authoring features/framework cannot depend on transport. Source review was rebuilt after changing the validator. Logs use inno-editor-automation-dispatch-, inno-editor-automation-boundaries and inno-editor-automation-source-current. Initial style/classification findings were corrected. No IPC or actual CLI product is claimed by these in-process checks; those are next, followed by the remaining approved issue and delivery work.
## Same-user automation transport

Named-pipe workers exchange bounded neutral frames; only the Editor owner thread dispatches actions. Current-user discovery directories use the portable Core IO owner. Completed response bytes are bounded independently from reserved request identities: eviction returns Indeterminate, never re-executes a mutation. Session/version/request checks, payload conflicts, disconnect compensation and worker retirement preserve the shared action/history lifecycle.

Seven Automation tests, the focused Core IO permission/publication case and fifteen-source style/XML review passed. The first transport run exposed a test fixture signaling completion before host disposal; completion now follows actual host retirement. Initial architecture findings moved portable directory permissions into Core IO. Logs use inno-editor-automation-transport- and inno-private-directory-tests, preserving failures. The Windows ACL branch ran locally; Unix permissions still need that environment. These are real pipe connections within a test process, not yet CLI or desktop product acceptance.

Product lifecycle integration and the actual CLI entry are next. All remaining approved UI, issue, cross-product and Docs delivery work stays open.

## CLI products and authored scene identities

The Editor CLI now runs independent windowless projects or attaches to an existing same-user session through the shared automation protocol. The normal Editor module lifecycle owns endpoints in both shared and desktop compositions. Project compilation completes before independent requests execute; competing writers receive advertised session identities. JSON line input, bounded files, cancellation, explicit saving, owner-thread dispatch and complete endpoint/host retirement share existing owners. Interface module lookup resolves active discovered modules without exposing arbitrary host services.

Three real-process integration cases pass: formal project-script create/component/property/compound Undo/Redo and explicit save/reopen, attached-client history and disconnect rollback, project occupancy and instance discovery, minimal file batches with earlier-result binding and no implicit save, and malformed-file rejection before project creation. The CLI dependency closure contains no ImGui or desktop hosting. Nine automation cases, 81 shared-host cases, 12 scene asset cases and 29 CLI reference-boundary cases pass. Affected-source review passes; desktop composition and final product parity remain separately outstanding at this checkpoint.

The process workflow exposed two actual defects: omitted generated JSON init properties lost declared defaults, and authored scene reopening used independent runtime instantiation, changing persistent identities. Request DTO setters now preserve defaults; SceneAsset.Restore uses the existing identity-preserving Core deserialize operation, rejects live conflicts and keeps independent Instantiate semantics unchanged. The prior host test expecting identity replacement was updated to require persistent identity preservation and fresh runtime addresses. First failures are retained. Matching logs include inno-editor-cli-process-ownership, inno-editor-cli-file-batch, inno-editor-host-persistent-identities, inno-editor-automation-protocol-defaults-fixed and inno-scene-authored-identity in the executing user's temporary directory.

This does not certify live desktop editing, the full UI writer migration, symbol enforcement, all six issue contracts, non-Windows products or Docs delivery. Continue those approved tasks.

## Session-owned runtime snapshot API

SessionSnapshots exposes only complete Serialize/Deserialize operations through the active owner-thread session scope. Each operation pins and releases the existing Core converter generation; neutral models are checked for live identity-bearing declarations, and the session supplies its canonical asset context. Decoding returns a candidate without applying it. Missing or incompatible asset resolution is diagnosed while retirement barriers remain intact. Cancellation is checked before admission and before publishing a result. Session retirement suspends new snapshot calls. No persistence format, registry replacement or legacy reader was introduced.

Five focused snapshot cases pass, including nested values/assets, corruption, missing references, wrong-thread and expired scopes, live-object rejection, distinct candidate state, unavailable custom composition and cancellation during a getter. The preceding combined snapshot/session/retirement run passed 18 cases; the additional cancellation case then passed with the focused suite. A formal installed Runtime .iplugin compiles for runtime deployment, executes its GameSystem, survives plugin replacement as neutral bytes, passes the actual old-generation unload barrier and decodes into the replacement type with canonical asset references. Seven-source style/XML/architecture review passes. Logs: inno-session-snapshot-contracts, inno-session-snapshot-runtime-regression, inno-session-snapshot-cancellation and inno-session-snapshot-plugin.

The Docs draft now contains a Runtime-script guide with Storage and owner-scheduled load examples. Full Docs example/website validation and storage persistence integration remain required before issue completion. The earlier desktop composition attempt compiled Hosting.Desktop but failed because the invocation omitted explicit BGFX shader platform/APIs; preserve inno-editor-desktop-cli-composition.log and repeat with the actual Windows ProductBuild.props/EditorProduct.props selections at the next stable desktop-product boundary. This is not a desktop pass.
