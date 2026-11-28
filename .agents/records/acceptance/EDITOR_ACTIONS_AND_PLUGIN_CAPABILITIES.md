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

## Outstanding acceptance

Request/catalog/query implementation is underway. Continuous-operation ownership, all presentation-to-action migrations, standalone and attached CLI process workflows, formal product parity and the six issue contracts remain incomplete. Source checks and managed headless contracts do not certify desktop interaction, macOS, static Player execution, actual IME/gamepad devices or formal plugin installation. Final source/API/projection checks and the planner-selected product matrix must use the completed implementation's inputs.

Authored product documentation remains owned by the explicit InnoEngine.Docs checkout and has not yet been updated for this change. No site publication or issue closure is claimed.
