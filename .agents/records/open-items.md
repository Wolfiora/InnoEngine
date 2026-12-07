# Open work and acceptance boundaries

[Current acceptance](acceptance/current.md) · [Active implementation](plans/ENGLISH_DOCUMENTATION_MODERNIZATION.md) · [Product documentation](https://github.com/Wolfiora/InnoEngine.Docs)

This ledger distinguishes unfinished implementation, missing evidence and external setup. Unexecuted work is not automatically a reproduced defect, and passing contracts do not certify every device.

## Avalonia Editor migration

- Ordinary installed Avalonia panel retirement passed formal macOS hot replacement and native Quit with a panel active. Avalonia 12.2.1 retained collectible contexts in separate fixtures with a plugin-defined `StyledProperty` or `RoutedEvent`. The macOS Panel, Modal and Drawer evidence also covers the shared content API. [Formal evidence](acceptance/EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#four-region-workbench-and-installed-axaml-recheck-2026-12-07) · [Upstream property registry change](https://github.com/AvaloniaUI/Avalonia/pull/22836).
- Repeat the upgraded Dock visuals and Bottom rail behavior on Windows and verify tree alignment under physical non-1× scaling. Formal macOS testing covered all 32 standard-panel placements, recursive splits in all four regions, floating, rail hover and custom icons. The tree passed macOS 1× and off-screen scale and DPI comparisons. [The latest macOS overlay](acceptance/EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#workbench-title-centering-and-divider-contrast-2026-12-07) covered centered drag titles, divider contrast and the Game icon. Reverse resizing and restart persistence of those latest styles and Console grouping with real repeated log entries remain unverified.
- Complete the Rider comparison in both themes and the platform interaction matrix. The updated full-width bottom tool window and grouped toolbar have macOS and Windows D3D11 WARP evidence. The patched Windows toolbar passed drag, restore and control interaction on WARP. Run controls, tool button density and tool window header actions still need visual comparison. Physical GPU rendering, monitor transitions and mixed DPI remain outstanding.
- Locate the retaining call in the formal macOS Editor's visible viewport. Device counts grew from 290 to 6591 when runs of the same visible Scene GPU fixture increased from 60 to 1800 frames. A hidden workbench and a standalone BGFX IOSurface blit and readback probe showed stable counts as frame count increased. Adding a wait/signal pool in a disposable native Avalonia rebuild did not eliminate the formal Editor shutdown warning.
- Complete input-matched managed, native, Release and Support Pack validation. [The prior managed shard](acceptance/EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#workbench-title-centering-and-divider-contrast-2026-12-07) finished with two failed owners. [Earlier evidence](acceptance/EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#avalonia-product-regressions-and-rechecks-2026-12-07) records the formal Workflows recheck and the matrix interruption during Support Pack generation.

## Active modernization

The approved API draft/main workflow supersedes mandatory paired PRs and full-engine certification as a website prerequisite. See [current API pipeline acceptance](acceptance/API_DRAFT_PIPELINE_2026_11_13.md). Current gaps are exact-source multi-platform API export, scoped example preparation/reuse, hosted synchronization and protected delivery activation. Historical macOS facts are retained explicitly until current producers replace them. Do not recreate retired documentation trees, paired callbacks or certificate publication gates.

External setup remains unresolved for organization-installed GitHub App credentials. Repository administration and Pages configuration were available, but repository secrets were empty and organization secret metadata returned HTTP 403. This is not evidence of a configured cross-repository App.

The full/extended Windows and macOS producers and an actual exact-artifact draft release passed at the inputs recorded in [full acceptance](acceptance/FULL_MATRIX_AND_DRAFT_RELEASE_2026_11_13.md). The full aggregate's certificate memory failure has a [locally verified normalization repair](acceptance/SOURCE_CERTIFICATE_NORMALIZATION_2026_11_13.md). Latest-candidate hosted reconciliation, protected source import, publication ordering and paired-PR activation remain incomplete. No old issue is automatically closed by this work.

[Run 43191512147](acceptance/CI_43191512147.md) completed 334 macOS checks, then failed a script-example receipt format mismatch. The corrected producer records separate canonical Runtime/Editor reference hashes; a real compiler-to-CI regression reproduces the first failure and passes after correction. Final hosted acceptance remains necessary.

[Run 43164720103](acceptance/CI_43164720103.md) completed with Windows success and diagnosed macOS documentation failures. The final macOS Editor capture is now available. Its incremental-certification gap now has an [implemented input-compatibility path and local acceptance](acceptance/DOCUMENTATION_INPUT_COMPATIBILITY_2026_11_12.md): unchanged owner/source/example evidence retains original provenance without inheriting cross-tree test passes. Final hosted acceptance and a trusted default-branch baseline are still required before claiming this publication path is operational.

## Preserved engine findings

The following findings come from the [baseline open-item ledger](https://github.com/Wolfiora/InnoEngine/blob/a4e44769715c0577fb0a4c13b2d14ad998ddd8e1/.agents/records/open-items.md) and its linked reports. Their historical evidence and unresolved distinctions remain authoritative; GitHub issue state must be checked before delivery.

| ID | Scope | Preserved finding and boundary |
| --- | --- | --- |
| R02 | Runtime coroutine admission | The private scheduler creates, ticks, stops and disposes but had no admission path. Implement the minimal real contract or remove unused state before claiming integration. |
| T01/T02 | Browser acceptance | Nonfatal console 404 attribution and score persistence across launches were not resolved by the bounded game runs. |
| B01 | Native diagnostics | Windows native source-encoding warnings remain owned by their component; dependency restore is a separately verified scope. |
| F04/F05 | Adjacent UI/2D hot paths | The original audit observed full pixel copies before GPU texture hits and repeated frame-cache bypass with nonempty viewContent. These consumer repositories are read-only in this task; do not claim their behavior was fixed here. |
| F06/F07 | Warm builds and cache maintenance | Historical preparation reread about 4.5 GB; a 5-second inventory attempt timed out while a 30-second dry-run completed. Existing integrity/ownership protocols alone do not prove low cost or eventual maintenance convergence. Preserve these as historical observations, not current measurements. |
| O01 | macOS/Metal | Keep historical timeout records. Commit 2dc37114 had passing Mac automated CI, while a Metal refcount warning also appeared on master. Its cause and manual Mac interaction were unverified; do not infer leak freedom or blame BGCS. |
| O02 | Repeated build work | The user removed fixed short feedback deadlines and extra old-version timing requirements on 2026-11-06. Detect redundant preparation, unexplained invalidation, lock/process stalls and comparable-workload regressions. Legitimate large third-party compilation does not fail merely for taking time. The current approved plan separately requires cold/warm comparable measurements. |
| O06 | XML/API semantics | Signature and example coverage does not prove every historical description states actual parameter, failure, ownership and lifecycle contracts. |

### Durable deletion identity

The original Identity requirement remains open: deleting orphan .imeta files after confirmed deletion conflicts with comprehensive recovery unless durable tombstones have explicit ownership. A rebuildable Library cache alone is insufficient. Any implementation must update writers, watchers, tests and current-format documentation together.

The previous source/XML review found AssetPipeline.Delete removes source and metadata while Library retains a tombstone. Documenting that limitation did not change engine behavior or complete the requested remediation.

## Missing or limited acceptance

### Script projection constructor artifacts

The documentation capture on 2026-11-13 found 25 Runtime and 52 Editor logical-reference constructors without matching public/protected constructors in the captured engine source. The stub writer emits visible constructors but does not suppress the C# compiler's implicit parameterless constructor when an implementation class has none. `ArtifactLease` is one concrete example. These declarations are retained in precise projection facts with `projectionOnly: true` and an explicit unsupported-construction constraint; they must not be presented as supported factories. Product compilation and runtime behavior remain unchanged in this documentation task. A separate compiler-owned change must verify both trimmed runtime and IDE paths before claiming that all generated construction paths match actual implementations.

### Collection handle identity observations

The documentation review of `IndexedObjectStore.Keys.cs` and `IndexedObjectStore.cs` found that `Clear` resets key IDs, while key validity checks the store, numeric ID and key type without a separate reset epoch. Recreating a key of the same type can therefore make an old key look valid again. `RemoveKey` also removes by numeric ID without using the owner check applied by normal key queries/updates. These are source-review findings, not newly executed failure reproductions. Product behavior remains unchanged in this documentation migration. Callers must discard keys after Clear and use only the exact owning store; a separate owner-scoped runtime fix and regression are needed before claiming durable stale/foreign-key rejection.

### Text and Animation cleanup observations

The English documentation review observed that TextRuntime marks itself disposed, attempts each face release and artifact disposal, clears its font map, and then disposes the backend while collecting failures. Animation's binding snapshot similarly clears provider state after collecting disposal failures. These current paths do not provide the deferred retry ownership used by Audio retirement. Product runtime behavior was not changed in this documentation task, and no new failure scenario was executed. A separate owner-scoped review is needed before claiming retryable cleanup for these services.

### Diagnostic failure reporting and removed log sinks

The Events/Diagnostics/Logging documentation review at c7c2e650 observed that DiagnosticHub's secondary Console.Error reporting can itself propagate, unlike LogRouter's protected fallback. LogRouter unregistration/quarantine removes a sink from later snapshots without disposing it, and an active batch can retain the earlier snapshot. XML and new task/reference prose now state these current boundaries. No runtime behavior was changed and no new failure reproduction was executed; review host release policies and diagnostic secondary-channel failure separately before claiming unconditional isolation or automatic release of removed sinks.

| Scope | Boundary |
| --- | --- |
| macOS ARM64/Unix | No local physical Mac. Manual Metal, physical displays, volume variants and complete publication scenarios require their own evidence; automated CI is revision-specific. |
| Browser | Original BGCS 4.1.2 Native and interpreter/AOT publications each ran 3,000 frames. This did not complete all interaction, score persistence or Browser combinations. |
| Rider | SDK entry/Task regressions do not prove actual Rider Run interaction. No separate Rider production branch exists. |
| GUI/devices | Reported Play/Edit transitions, window changes and shutdown do not certify all DPI/focus/input, audio perception or long-running scenarios. |
| U07 filesystems | Native input comparisons require actual Windows case-sensitive directories and both macOS volume modes. An earlier attribute-enabling probe was denied; path resolution does not prove all volume semantics. |
| U08 historical SDK failure | A historical runner produced an internal MissingMethodException. Its absence in later runs does not establish a root-cause fix or a reproduced engine defect. |

## Earlier resolved scopes

Original findings and results remain in their reports, rather than being re-certified here:

- [Editor UI final acceptance](acceptance/EDITOR_UI_FINAL_ACCEPTANCE_2026_10_30.md) closed the applicable local dd5979c6 implementation gaps: menus, Graph, Console, Stats, work controls, UI workflows, input/scale, 100 open/close cycles and ten reloads. The original paired samples included worst dirty-inspection P95 of 24.5695 ms; roughly 32 ms for a 2,000-node graph and 73 ms resource search were still product costs, not a universal 60 FPS guarantee. Both initial and follow-up graph-tail samples remain.
- [Priority fixes](acceptance/PRIORITY_FIX_ACCEPTANCE_2026_10_25.md) record F02/F08 Coroutine retirement (40 Debug and 40 Release cases, plus 62 Runtime cases) and F01 Browser LibraryImport/AOT work. Runtime tests do not prove R02 admission.
- [Standard restore acceptance](acceptance/STANDARD_NUGET_RESTORE_ACCEPTANCE_2026_10_26.md) records normal csproj/PackageReference restore and actual assets/package identity, without per-project/platform dependency lock inventories. Restore/compilation evaluation isolation prevents mixed new DLLs and old package content; this does not close warm-build cost findings.
- [Plugin events/Identity acceptance](acceptance/PLUGIN_EVENTS_IDENTITY_ACCEPTANCE_2026_10_22.md) closed that report's R01/R02. Those IDs are distinct from this ledger's Runtime admission R02.
- [Logo acceptance](acceptance/LOGO_BRANDING_2026_11_07.md) records the corrected Inno.Testing.Editor.Native non-runner classification and final Windows acceptance. Its PlayMode/Performance consumers retain their original layers and native requirements.

The baseline also records explicit platform/distribution contributions replacing shared platform tables and inferred SDK paths; official BGCS generation without package/source patches; protected frozen-input consumers; lease-protected cache retirement; Task workspace protection through restore/evaluation/loading; and Support Pack staging/index ownership. Preserve those protocols and their actual evidence. They do not prove that all engine issues are resolved.
