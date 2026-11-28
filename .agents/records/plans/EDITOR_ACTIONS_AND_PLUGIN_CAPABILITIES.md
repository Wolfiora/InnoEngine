# Editor actions and plugin capabilities

## Scope and delivery

The approved work continues on `feat/extend-plugin-contracts`, preserving `e5c783ba`. Deliver one engine pull request targeting `master`. Product documentation belongs in the explicitly selected InnoEngine.Docs checkout on `draft`; this record does not publish the website. Commit and PR titles use `type(scope): description`.

The acceptance scenario creates an object, adds a component and changes a property through desktop UI, an independent headless CLI and a client attached to the running Editor. All three use the same action implementations and history. One Undo reverses the transaction; one Redo restores identities and references. No retired APIs, forwarding projects or compatibility readers remain.

## Implementation sequence

1. Move Editor source, tests and benchmarks to their own roots. Update project paths, solution ownership, rules, validators and active references without changing assembly identities. Verify this change independently.
2. Separate inspection metadata from ImGui drawing and shared authoring hosting from desktop hosting. A headless host must load formal plugins without a window or ImGui.
3. Evolve the existing action catalog and router into typed descriptions, requests, results, read-only queries and client-owned continuous operations. Remove presentation from action execution. Preserve intentional target/area/priority dispatch and report ambiguous candidates.
4. Repair dependent composite history (#72): validate protocol availability up front, validate changing state per step, compensate completed steps on failure, preserve stack position and fault on failed compensation.
5. Route all authoring mutations through actions, including panels, inspection, graph, assets, settings, play and workspace actions. Enforce boundaries through project and symbol analysis.
6. Implement the CLI and local same-user automation transport. Independent and attached modes share actions, queries and history. Cover project write ownership, request deduplication, disconnect, cancellation, conflict and explicit save.
7. Expose session-owned snapshot serialization (#63), fixing the serialization generation for each operation and leaving storage publication with Storage. Decode and validate candidates before application.
8. Implement isolated preview sessions (#65), with explicit initial state and independent identity, input, storage and resource ownership.
9. Route neutral IME and gamepad events to focused viewports (#66), including composition consumption, popup ownership, disconnection and preserved event order.
10. Correlate extension activation failures with Missing content (#73), retaining neutral diagnostic identities without retaining collectible objects.
11. Validate formal runtime API, generator and Player support inputs (#74) before expensive compilation; prove a Graph plugin through Editor compilation and static Player execution.
12. Complete formal plugin and product acceptance, XML, script projections, architecture checks and Docs author guidance against the final inputs.

## Ownership constraints

Reuse Core IO, Events, Identity and Serialization, the existing extension catalog, History and SceneEdits. Runtime and domain services do not depend on Editor execution or transport. Interactions does not depend on concrete features or UI. Presentation reads snapshots and submits explicit actions. Domain owners implement mutations and compensation. Automation translates messages only. Hosting owns threads, sessions, resources and retirement. Do not restore the global required-capability string table.

Annotations retain their Runtime assembly scope and Authoring script projection. Distinguish annotation metadata from Editor execution in Player closure validation. Published descriptors and history retain neutral identities and values, never plugin types or delegates across generations.

## Progress and evidence

- Initial source identity: `e5c783ba` on `feat/extend-plugin-contracts`.
- Stage 1 source migration is committed as `2be7e9e8`. All 30 Editor source projects and their tests/benchmarks use the new roots, with relative references, solution nesting, rule selection and validator ownership updated. The unified plan evaluated the new project graph. Source architecture validation passed for 940 affected sources and evaluated ownership for 275/275 projects. The migrated Interactions suite passed all 48 tests. Architecture tooling regression tests passed all 57 selected cases. No desktop, Player or cross-platform product acceptance is claimed.
- Stage 2 inspection separation is implemented. `Inno.Editor.Inspection` owns standard metadata queries and immutable neutral descriptions, with no rendering references. `Inno.Editor.Inspection.ImGui` owns drawing, its registries and script exports. Standard metadata drawers were removed; presentation reads the shared metadata and cannot relax its visibility/read-only constraints. Consumers and native test ownership moved with their actual responsibilities. Three metadata tests passed without loading ImGui; six Windows native inspection tests passed using the explicit matched dependency selection; Inspector consumer compilation passed without warnings. Source architecture/style/XML checks passed, and 20 reference-boundary cases passed, including rejection of Inspection referencing its ImGui adapter. Desktop hosting separation, complete script-projection acceptance and authored Docs updates remain outstanding.
- The initial unfiltered source review found 2,770 existing style violations outside the changed scope. The affected-source review passed; this is not a claim that the repository-wide style baseline is clean. Temporary review launcher failures (incorrect argument form, then file-app JSON reflection defaults) were corrected without changing engine behavior; their logs were retained.
- Prior RuntimeSubsystem validation applies to its original inputs only; it does not certify this change.
- Stage 2 hosting now separates `Inno.Editor.Hosting.Desktop` from `Inno.Editor.Hosting`. Desktop retains the existing Shell, window, rendering and ImGui lifecycle. Both use `EditorProject`, which owns a Core IO exclusive project write lease, assets, settings, plugins and formal compilation. The shared `EditorHost` uses the existing interaction runtime without presentation. `EditorAuthoringProduct.props` declares the shared feature closure; hosts do not retain unused feature references. Three headless host contracts pass: discovered scene edits with identity-preserving Undo/Redo and no loaded ImGui or Panels, competing project ownership and reopen after disposal, and precancellation without project creation. The 11 existing desktop startup/command-line contracts and 23 project-reference boundary cases pass. Desktop host compilation passes without warnings. SDK evaluation resolves 279/279 project owners. These are host and composition contracts; formal plugin install/reload, CLI process transport, complete script projection and actual desktop interaction remain pending.
- Future evidence must distinguish managed contracts, real headless/attached processes, native products, static Player, macOS and actual IME/gamepad devices. Missing platforms or hardware remain outstanding; related issues must not be closed on simulation alone.

Next action: implement the shared typed action chain and dependent history replay, then migrate presentation callers and introduce the CLI products.
