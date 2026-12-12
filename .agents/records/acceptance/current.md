# Current acceptance

[Open work](../open-items.md) · [Implementation ledger](../plans/ENGLISH_DOCUMENTATION_MODERNIZATION.md) · [Historical evidence](README.md)

## Process-isolated project scripting

[Implementation plan](../plans/PROCESS_ISOLATED_SCRIPTING.md) · [Draft PR #137](https://github.com/Wolfiora/InnoEngine/pull/137)

Implemented through product source revision `bfb813f0b21d0459a741b41aec0c3c99abbdff56`. Build persists bounded package asset images shared by Compiler and IDE projection. The compiler verifies published artifacts by digest. The supervisor retains each artifact lease until its process exits. The private Editor role authenticates before creating an engine host and can restore an ordered detached scene set into its own RuntimeSession during preparation. The production editing and Play paths still use the in-process project module owner.

| Status | Scope and evidence |
| --- | --- |
| Passed at `bfb813f0b` | macOS ARM64, .NET 10.0.402, Debug. Source architecture and selected compiled API checks passed. Twelve protocol, six process integration, 71 scene, nine RuntimeSession and 33 Editor Play Mode tests passed. The process fixture restores scenes with no external asset dependencies, rejects a missing active scene, and retains old authority on rejection. Candidate scene lifecycle callbacks are deferred, and the scene suite confirms activation on the first admitted frame. |
| Passed at `b3d617770` and earlier matching inputs | Ten protocol tests, eight process-owned directory tests, 133 Asset Pipeline tests and 16 Compiler tests passed. Four Windows-only Compiler cases were skipped. The generation cache repaired a same-length PDB corruption without recompiling. Compiled API validation for the worker composition passed after declaring its direct generated public dependencies. |
| Passed, process probe | At `32979d0da` and before the subsequent source-capture and authority changes, the compiler-to-supervisor probe completed 1,000 generations and rejected ten damaged PDB candidates. Peak artifact claims were two and peak artifact bytes were 201,800. Disposal left zero generation directories or registrations. Prepare p50/p95 was 320.8/505.1 ms. Publish plus retirement p50/p95 was 19.1/44.5 ms. The probe used a test host and did not measure memory high-water, frame time, or all descendant exits. |
| Passed, earlier input | Official macOS Editor and CoreCLR Player on `6f75219724cbe1e24d92c42b7958ed55cdf37240`. Reopening reused the 1.0.0 index and the explicit no-op reload launched zero observed SDK children. Reopen itself launched two observed direct SDK children. Updating only the dependency re-ran restore and package evaluation, updated the generated IDE reference, and ran 2.0.0 in both Editor Play and the ordinary packaged Player. The [recording](https://app.devin.ai/sessions/60b3ccc62ae94a3190d4f413cf2705bc?testRecording=1866b009-d98e-4e3b-85bf-074a9ce15097) covers reuse, package change and Player startup. The minimal scene gave no render output. |
| Failed | The `f19fd6d66` fast validation produced 32 Passed and 71 NotApplicable checks before failing its final input-stability verification. That run cannot certify unified validation. |
| Failed performance targets at `b3d617770` | The paired 250-script probe measured 5 cold runs, 20 unchanged requests and 20 method-body edits per fixture. Unchanged compiler-result p95 was 78.0 ms without NuGet and 110.0 ms with NuGet against the 100 ms target. Method-body edit to joint DLL/PDB publication p50 was 555.0 ms and 628.7 ms against the 500 ms target. Warm requests had zero observed direct SDK processes at about 10 ms sampling resolution. The isolated publication safe point and first executed frame were not measured. |
| Blocked pending packaged execution | Source and managed build checks do not establish an installed Editor or Player pass. The official macOS Editor build required restoring the pinned native inputs. Installed Windows, Browser Wasm and NativeAOT acceptance remains outstanding. |
| Outstanding implementation and verification | Editor-owned worker publication and retirement, worker asset reference closure, live world and Missing state transfer, state catch-up and rollback, stale command and event rejection, Play and Preview cutover, Animation routing, cross-process Game View, continuity of a single CLI attachment across a worker switch, and production memory and child-process bounds. |

The recorded first failures include the macOS pipe path limit, a test fixture using a non-collectible context, the initial architecture findings, and serialization requesting an asset resolver for a component with zero asset dependencies. The retries shortened the pipe name, used the supported module lifetime, corrected style and dependency placement, and required an asset resolver only when the scene state references assets. The first macOS Editor build stopped at an absent pinned BGFX tool. The retry restored the exact submodule checkouts without changing their commits.

## Third-party runtime plugins

The approved Editor relocation, shared actions and remaining plugin capabilities are **in progress**. [Editor action acceptance](EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md) records the actual commit identities, bounded checks and outstanding product requirements separately from the earlier runtime-plugin delivery.

The Avalonia migration is **in progress**. [Product evidence](EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#avalonia-product-boundary-and-windows-compute-2026-12-07) covers the headless Build CLI boundary, native product selection and Windows Compute compilation and dispatch on WARP. The [latest bounded evidence](EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#avalonia-product-regressions-and-rechecks-2026-12-07) includes macOS Editor Workflows, Lifecycle and targeted native tests, Player branding on both platforms, the Windows toolbar drag retest on WARP and the earlier matrix interruption. [Open work](../open-items.md#avalonia-editor-migration) tracks the remaining implementation, release and device acceptance.

The [plugin acceptance record](PLUGIN_RUNTIME_CONTRACTS.md) traces the installed fixture, per-owner checks, benchmark inputs and extension boundaries for [PR #121](https://github.com/Wolfiora/InnoEngine/pull/121).

The [formal macOS four-region workbench and installed AXAML check](EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#four-region-workbench-and-installed-axaml-recheck-2026-12-07) passed the sole-tab float regression, layout restoration and the ordinary two-generation AXAML lifecycle including native Quit. The [workbench panel matrix](EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#workbench-panel-matrix-and-drag-presentation-2026-12-07) records the 32 exercised placements, nested splits, themed drag targets and resized Bottom rail alignment. The physical display, product matrix and Avalonia custom registration checks are tracked in [open work](../open-items.md#avalonia-editor-migration).

The [latest Dock evidence](EDITOR_ACTIONS_AND_PLUGIN_CAPABILITIES.md#workbench-title-centering-and-divider-contrast-2026-12-07) records the macOS blank-project overlay validation of centered titles, contrasting dividers and the Game glyph, the completed prior managed result with two failed owners, and the separate Windows WARP product smoke.

The approved API draft/main replacement is **in progress**. Its current implementation and exact local evidence are recorded in [API draft pipeline acceptance](API_DRAFT_PIPELINE_2026_11_13.md). Mandatory paired PRs and the full-engine documentation publication certificate are retired responsibilities; they are no longer completion gates for this design. Current API producer, example preparation, remote draft synchronization and publication evidence remain outstanding.

The following observations describe the preceding implementation and retain their original inputs. They are historical evidence, not certification of the replacement.

## Previous implementation evidence

| Area | Current result and evidence |
| --- | --- |
| Source integration | Master/logo commit `259e8a636c19c447f2c703c0a64e2f070f9030c3` is merged into `ai-pipeline`; no other-session source edit was included. |
| Content migration | All 454 original product files have verified dispositions: 364 reviewed destinations, 73 approved native/generated API retirements and 17 byte-identical historical images. See [legacy cutover](DOCUMENTATION_LEGACY_CUTOVER_2026_11_12.md). |
| Website and coverage | The current projection contains 3,656 pages, all 252 project entries and 18,874 selected declarations: 12,276 host and 6,598 actual Runtime/Editor script declarations. Docs run `43264382083` passed production rendering, 190 Node cases and 87 browser journeys at `a36a3971`; its source job blocked absent authenticated evidence. The certificate follow-up passed 199 local Node cases and the complete rendered projection. Six real task queries reach their authoritative guides first. Page counts are not behavioral proof. |
| Queries | Independent `Inno.Tooling.Documentation`, explicit preparation, immutable snapshot readers and structured transport-independent requests. [Protected snapshots](DOCUMENTATION_REFERENCE_SNAPSHOTS_2026_11_11.md), [writer samples](DOCUMENTATION_WRITER_CONCURRENCY.md) and [query preparation](DOCUMENTATION_QUERY_PREPARATION.md) retain their actual test and measurement scopes. |
| Rules and skills | All 241 original rules and 58 complete units remain registered in English. Eight documentation units now have one authority in Docs. [Rule ownership acceptance](DOCUMENTATION_RULE_AUTHORITY_2026_11_12.md) covers explicit loading, provenance, budgets and rejection behavior. |
| Validation selection | Actual project/tool input closures, explicit prerequisites, distinct evidence layers and the [private Console dependency regression](CI_43067538817.md). Necessary behavioral consumers remain selected. |
| Source inspection | Read-only evaluated reference preparation and actual empty Browser/macOS Player surfaces are implemented. [Missing-capture execution](CI_MISSING_REFERENCE_CAPTURE_2026_11_12.md) retains blocked requirements rather than green empty discovery. |
| Evidence and publication | [Source certificates](DOCUMENTATION_SOURCE_CERTIFICATES_2026_11_12.md), [protected relay](DOCUMENTATION_EVIDENCE_RELAY_2026_11_12.md), and [unchanged-input compatibility](DOCUMENTATION_INPUT_COMPATIBILITY_2026_11_12.md) have local positive/negative checks. Docs projection and source certification are separate; retrying late evidence consumes the successful preview artifact. Final hosted compatibility and protected activation remain outstanding. |
| Legacy | Engine product documentation, old Wiki/query implementations, old switches and duplicate documentation-rule text are removed. Historical evidence and legal provenance remain. |

## Hosted evidence

The [full matrix and draft-release record](FULL_MATRIX_AND_DRAFT_RELEASE_2026_11_13.md) records 340 passed Windows checks and 338 passed macOS checks at `4471fe4d`, all ten warm samples without Native producer or binding-generator execution, and actual Debug/Release 1,000-cycle panel journeys. Its aggregate failed on repeated input serialization; [normalized source evidence](SOURCE_CERTIFICATE_NORMALIZATION_2026_11_13.md) preserves the original failure and exact local repair. The later script candidate run `43264340393` remains in progress at this checkpoint.

Draft-release run `43263420182` successfully uploaded the exact qualified default-branch Editor and Support Pack artifacts and retained draft release `443247193`. No formal publication occurred. This closes the artifact-upload rehearsal for that default-branch source, not source acceptance for the unmerged feature branch.

Engine [run 43164720103](https://github.com/Wolfiora/InnoEngine/actions/runs/43164720103) completed with Windows success and diagnosed macOS failures. The [retained analysis](CI_43164720103.md) records their actual scope and corrections. Full [run 43191512147](https://github.com/Wolfiora/InnoEngine/actions/runs/43191512147) tests `977655a3` with its exact Docs candidate. Its macOS checks passed before a [script-example receipt format failure](CI_43191512147.md). Subsequent rule batching, input compatibility and receipt corrections do not belong to that run and need matching acceptance.

The retained [Windows failure analysis](CI_43067538817.md) records 331 passed checks, five failures and one blocked release bundle. The diagnosed reference bootstrap and script CLI failures were corrected before the current run. Its ten warm samples preserve all original observations; no third-party producer or binding generator ran in those warm builds. That result does not certify the corrected candidate.

Docs [run 43210727247](https://github.com/Wolfiora/InnoEngine.Docs/actions/runs/43210727247) passed projection, 188 Node cases and 72 browser journeys, then failed the independent source-certification job because authenticated matching source evidence was not available. Earlier failed attempts remain preserved. Missing source evidence remains blocked; the successful projection does not need rebuilding solely to retry that gate.

## Required completion work

1. Finish the current platform run, inspect actual failures and reconcile follow-up tooling changes; the macOS Editor source facts have been retrieved.
2. Bind the final engine and Docs candidates, complete source/API and executable-example certification, and reconcile every required hosted result.
3. Exercise protected evidence import, paired-candidate ordering and verified Pages promotion within actual permissions and review requirements. The qualified default-branch draft upload rehearsal is complete.
4. Reconcile final query/performance observations, migration inventory and legacy removal against the final inputs. Do not repeat valid checks solely for commits or reports.

The Docs repository is public, with `main`, Pages custom Actions and required `Documentation validation`. The engine requires `Engine validation`. Configuration is not a successful deployment. Repository-level App credentials were absent; organization credential inspection returned HTTP 403. Restricted GitHub App installation/credentials and protected default-branch activation remain external prerequisites. Draft PRs are not merged or made ready automatically, formal releases remain user-controlled, and #75 remains open.

## Preservation and disk ownership

The unrelated Editor Assets source edit retains its original hash and is excluded from commits. Local output uses registered owners and reader protection. Obsolete Docs generations, exited-process payloads and the owned 18.3 GB Debug validation workspace were retired; an unverifiable metadata owner was retained and reported. First-failure archives remain intact. C-drive free space was approximately 46 GiB at the latest check; this is a point-in-time observation, not a cleanup entitlement.

Earlier acceptance remains in [the baseline summary](https://github.com/Wolfiora/InnoEngine/blob/a4e44769715c0577fb0a4c13b2d14ad998ddd8e1/.agents/records/acceptance/current.md) and unchanged reports. Manual physical-device, IME, subjective usability and unsupported-platform scenarios remain unverified unless matching evidence explicitly records them. No historical green result is promoted to current certification.
