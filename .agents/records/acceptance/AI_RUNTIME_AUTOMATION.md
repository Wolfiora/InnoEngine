# AI runtime automation

[Plan](../plans/AI_RUNTIME_AUTOMATION.md) · [Current acceptance](current.md)

## Scope and status

See the [Headless B ledger](../plans/EDITOR_HEADLESS_B.md) for current acceptance on `feat/ai-runtime-automation` ([PR #124](https://github.com/Wolfiora/InnoEngine/pull/124)). The earlier product flows below used a hidden surface. They are historical and do not certify the new windowless product.

## Headless B development evidence

- Managed checks on macOS used SDK `10.0.402`. Application (136 cases) and Scripting (85 cases) covered composition, project lifecycle, project tests, cold scene targets and cancellation during Preview readback. Automation integration covered version negotiation, bounded queue control, typed MCP cancellation independent of edit cancellation, and connection-owned artifact replay. Core Mathematics (25 cases) and Runtime random (2 cases) exercised the deterministic stream and scope behavior.
- Reproduce from the engine root with `dotnet test` for `tests/composition/editor/Inno.Editor.Application.Tests`, `tests/editor/features/Inno.Editor.Scripting.Tests`, `tests/editor/automation/Inno.Editor.Automation.Tests` and `tests/foundation/core/Inno.Core.Mathematics.Tests`; select `RuntimeRandomTests` in the Runtime suite. Use `validate plan` against the PR merge base for the required checks, not these individual suite totals as a substitute for the matrix.
- The attached MCP EOF regression first observed only the initialize reply and no deferred action reply. After the fix, the admitted action returns one successful reply before exit; the complete Automation suite passed (22 cases), including cancellation.
- The Automation suite passed (23 cases) with the per-connection artifact budget regression. An IPC client filled its 16 MiB decoded-byte allocation, then received a successful metadata-only receipt that remained queryable. A separate client could still retain bytes. Host-wide saturation, timed expiry and real PNG parity remain unverified.
- Attached IPC and MCP checks distinguish deferred requests from active edits: a request awaiting completion reports `Running`, while a successful edit open or inspection returns a `Succeeded` receipt with the active edit in its payload. Lookup and replay preserve the original edit identity without creating another edit. The deployed CLI journey remains unverified.
- The macOS Editor product build failed twice during native BGFX preparation with errno 28. A later retry failed linking Shaderc because a Mach-O member in `libspirv-optRelease.a` was not 8-byte aligned. No runnable product was verified. macOS still needs physical Apple Silicon service startup before login. The locked BGFX D3D11 path calls [DXGI window association](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/nf-dxgi-idxgifactory-makewindowassociation) without a window; Microsoft documents failure in Session 0. Injecting a hardware device alone does not skip that branch. The Windows factory refuses startup until a hardware-only offscreen integration is verified.
- Capture binds the copied frame to the viewport generation. Core IO owns the flushed same-directory candidate; Preview makes a single cancel-or-commit decision before atomic installation. The focused Core IO suite passed (14 cases), including cancellation after staging, cancellation after commit, and a failed create-only commit. This does not verify deployed IPC receipt races or physical GPU drain.
- The managed Rendering Runtime regression reproduced a resize exposing the previous texture before the new target revision was written. The target store now rejects that stale revision and makes the replacement available after its first write; the Rendering Runtime suite passed (85 cases).
- Rendering Runtime reports shader and texture readiness for the exact output and frame, after successful device submission. Its suite passed (87 cases), including independence from another output with pending or failed shader compilation, and withholding readiness on failed submission. The Application (136 cases) and Scripting (85 cases) suites passed with the output-scoped capture changes. Scripting preserves the existing PNG when a render dependency fails or the readback frame is stale. These suites do not verify physical GPU pixels.

## Committed input identities

| Commit | Phase | Behavior and matching evidence |
| --- | --- | --- |
| `c281f2c6` | 1 | Declaration mismatches report the expected argument and target contracts. |
| `032062ce` | 1 | `scene/properties` lists hidden serialized properties with the Inspector condition that hides them. Structured property cases passed (18). |
| `c49d2e6e`, `58224e8c` | 2 | `scene/*` queries resolve objects in Preview worlds; Preview worlds reject authoring actions; runtime world registration stays out of the script API. Preview and Scene query cases passed (10). |
| `2ac06c5e`, `a53a69c0` | 3 | The windowless host composes Play Mode; `play-mode/enter`, `exit`, `pause`, `resume`, `step` and `play-mode/state`. Existing Play isolation, temporary history and save refusal are unchanged. |
| `fdc3ad0a` | 4 | `runtime/input` delivers keyboard, pointer, scroll, text and gamepad events to a Preview or Play world through the existing viewport input routing. Hosting 128/128. |
| `34740678`, `b6104595` | 5 | `InnoEngine.Core.Random` is bound per `RuntimeSession` like `Time`; `randomSeed` on `preview/start`, `play-mode/enter` and `[PlayTest]`; `preview/step {frames}`; `runtime/run-until` with a frame bound. |
| `0d9c562c`, `189aa9d6` | 7 | `editor/logs` with stack traces and the `events` operation over a bounded journal; MCP lists 11 tools. Automation 16/16. |
| `3fe914c8`, `db26d64f` | 8 | `*.test.cs` compile into a Tests scope excluded from Players; `[EditorTest]`, `[PlayTest]`, `test/list`, `test/run`, `test/results`. Hosting 130/130, Scripting 85/85, Automation integration 7/7. |
| `6b421b6e` | 9 | `scene/duplicate-game-object`, `scene/copy-component-values`, `scene/set-properties`, one history entry each, full rollback on failure. `ScenePropertyAssignment` became a struct; `SceneSubtreeSerialization.Duplicate` is new public API. Hosting 133/133, Scene 70/70, Scripting 85/85. |
| `5efb0e7b`, `734ce637` | 10 | The Editor CLI skill describes worlds, input, stepping, logs, events, tests and the headless platform Editor. |
| `ef277405` | 10 | `execute` infers the argument contract when an action declares exactly one; otherwise it lists the candidates. |
| `f8ec91f6` | 10 | Preview and Play advance inside their own game UI runtime scope instead of the Edit world's. |
| `f394686c` | 6 | `InnoEngine.Editor --headless run --project <p> --stdio|--mcp` runs the shared CLI over the complete default engine (input, storage, text, UI, animation, muted audio) without presenting a window. |
| `5142b3f4` | 10 | `runtime/run-until` compares a dot-separated member path such as `localPosition.y`; a missing member is InvalidArguments. Hosting 133/133. |
| `72672d8b` | 6 | A `window = null` Bgfx device passes a 0×0 headless resolution, which Bgfx requires; it initializes on Metal. |
| `9c189b21` | 6 | The headless platform Editor owns a hidden platform window as the primary surface and renders through the ordinary window-backed Bgfx path; it never shows the window or draws Editor UI. Editor UI texture registration is optional without a presentation context. |
| `a35f9ca4` | 10 | `preview/stop` and the test runner leave a Preview retiring while its session drains owned work; the next update completes retirement. |
| `3c3f5e5a` | 10 | `scene/set-property` names the property and expected value contract when the contract is missing or wrong. |
| `8b816deb` | 10 | `sessions list` probes records concurrently and reports exited Editors from their process IDs without waiting for IPC timeouts. |
| `b672c49f` | 10 | The Editor CLI skill describes capture readiness (`outputReady`) and texture streaming. |
| `5ce3980e` | 6 | `preview/render` without dimensions renders at the reference size of `GamePresentationSettings`, the size Game View and Players use. Hosting 133/133, Scripting 85/85. |
| `3ab3018f` | 10 | `preview/capture` is one awaited request: it renders when needed, waits for compiled shader and texture artifacts and three settled frames, reads back and writes the PNG, then returns `path`, `mimeType`, `width`, `height`; a 60 second bound names the unfinished stage. Deferred actions stay admitted in the request ledger (`result` reports Running) and reply on their connection. MCP can append the PNG as image content. Scripting 85/85, Automation 17/17. |
| `d0e762f2` | 10 | `entry/InnoEngine.Editor.Cli` is removed; `InnoEngine.Editor --headless run`, `attach` and `sessions` serve the shared CLI. Automation integration 7/7 against the platform Editor, Architecture integration 475/475 (DocumentationPublication needs Python 3.12 on PATH). |
| `1b4a7ebb` | 10 | MCP inline capture is limited to successful `preview/capture` results whose absolute PNG path matches the request, with matching MIME type, a PNG signature, and the 16 MiB limit. |

## Practical FlappyBird runs (macOS ARM64, `5142b3f4`)

Headless platform Editor over stdio, Samples `807299b`:

- Discovery, `scene/scenes`, `preview/start {randomSeed:7}`, `scene/objects`, `scene/properties`, `runtime/input` Space, `preview/step`, `runtime/run-until localPosition.y` all Succeeded.
- `scene/set-property` on a Preview object: Unavailable, "The target does not belong to an editable serialized scene."
- Unsatisfied bound: "Property 'localPosition.y' was -4.855 after 30 frames without satisfying Greater 1000."
- A Preview reference after `preview/stop`: "The exact target is unavailable in this Editor session."
- `test/run` FlappyBird: 2/2 Play tests passed with seed 7; `editor/logs` and `events` returned the session's records.
- The same flow over MCP: `initialize`, `tools/list` (11 tools), query, execute, events and tests succeeded; failed statuses set `isError`.

The removed lightweight `InnoEngine.Editor.Cli` could not run FlappyBird Play tests because it composed only input and storage for runtime worlds ("No active 'ui' execution scope"); `d0e762f2` removed it.

Attached CLI against the visible Editor at `5142b3f4`: `preview/capture` reached `Completed` three times. Those PNGs were 720×1280 because the demonstration script passed portrait dimensions; they are superseded below.

## Headless rendering (macOS ARM64 Metal, `5ce3980e`)

`InnoEngine.Editor --headless run --project FlappyBird --stdio`, `preview/start {randomSeed:7}`, `preview/render {}`, Space through `runtime/input`, `preview/step`, then `preview/capture` after `play/previews` reported `outputReady`: three captures Completed as 1280×720 RGBA PNGs of the title, flight and game-over frames with real scene and Canvas pixels. Before the hidden window, the same flow wrote fully transparent PNGs.

Visible Editor at `a35f9ca4`: attached `test/run` passed FlappyBird 2/2; before that fix the visible Editor failed `SpaceStartsARun` with "Runtime session … is still draining owned work".

## One-call capture (macOS ARM64 Metal, before inline image hardening)

Headless stdio, FlappyBird at Samples `2ded2ac`, `preview/start {paused, randomSeed:7}` with no `preview/render` and no polling: the first `preview/capture` Succeeded after 2.08 s with the complete title frame (scene, pipes, bird and Canvas panel) at 1280×720; captures after flaps and after 300 frames returned in 0.18 s and 0.23 s with the flight and GAME OVER frames. A relative path was InvalidArguments; a capture after `preview/stop` reported that the exact target is unavailable. Over MCP the same capture Succeeded in 1.96 s with `isError: false` and one `image/png` content item byte-identical to the file.

## Historical product acceptance at the hidden-surface revision

Engine `1b4a7ebbc4f4d78a2252da030a7cae9aebe93fe6`; base `5548e966777827859d02ccd5772b3e9e73709778`; Samples `2ded2acc8d1b07fcbe594aca53bf75955b7efe61`.

| Surface | Observed result |
| --- | --- |
| macOS ARM64 / Metal, headless stdio and MCP | Each discovered the catalog, captured the full 1280×720 FlappyBird output on the first call without `preview/render` or polling, and passed both Play tests. MCP returned the PNG bytes written by the Editor. Input, stepping, member-path conditions, logs, events and Play transitions worked; Preview authoring, relative PNG paths and retired Preview targets were refused. |
| macOS, visible Editor with attached CLI and MCP | Scene mutation changed the live Editor and undo restored it. Play accepted Space without writing Play changes back to Edit. Both tests passed; attached MCP returned the correct 1280×720 image and refused an invalid path. |
| macOS, two fresh headless Editor processes | The same FlappyBird scene and bird had the same persistent IDs under different Editor session IDs. This verifies rediscovery for saved Edit objects, not portability of runtime addresses or behavior across script reload. |
| macOS, isolated script visibility fixture | `[SerializableProperty(PropertyVisibility.RuntimeGet)]` exposed a read-only runtime value to `scene/properties`; an unmarked public getter did not become part of the query contract. The fixture did not change the committed Samples project. |
| macOS, focused `PreviewPluginTests` | The current-source lifecycle test passed, including Editor-side capture cancellation without writing the canceled PNG. This does not cover cancellation at the MCP protocol layer. |
| Windows x64 / D3D11, headless stdio and MCP | The unified Editor built. After `preview/start`, first-call capture at 1280×720 RGBA took 2.315 s over stdio and 2.531 s over MCP, without `preview/render` or polling. MCP returned exactly the bytes written to the file; both transports refused a relative path and passed both Play tests. |
| Windows x64 / D3D11, visible Editor | Verified scene inspection, entry into Play and exit restoring Edit. The temporary fixture used the default window layout; all 73 tracked project files matched the fixture inputs. Real keyboard retry/flap and standalone Player startup at these inputs were not verified. |

The [macOS evidence](https://app.devin.ai/sessions/cf3468634fec4706a6b6cfa5bda373db) includes `macos-final-1b4a7ebb-edited.mp4`, the Editor Play and test-result screenshots, the headless screenshots and the attached MCP PNG. The [Windows evidence](https://app.devin.ai/sessions/15b8ef1a256c49d8963c309ef3e5c567) includes `evidence-1b-2ded2acc.zip` (report, logs and headless PNGs), full Editor Edit/Play screenshots, and `windows-editor-1b-2ded2acc-edited.mp4`. The separate standalone macOS Player screenshots are historical; neither platform's Player is certified by the current-source recordings.

## Historical semantic review and boundaries at the hidden-surface revision

- **Ownership and extension:** GUI and external callers resolve the same declarations; the MCP adapter translates transport messages, while Editor actions and queries own Editor state. New actions and queries belong in the owning Editor feature or plugin and do not require a CLI/MCP tool registration. A new platform needs its Editor product composition, surface and renderer backend; it should not fork the capture action. Preview capture owns the offscreen target and completion.
- **Mutation and identity:** Undo and transactions stay in the Editor. Preview is read-only; Play cannot persist authoring changes to Edit. Persisted identity is useful for rediscovery; a live target still needs the current runtime address, and retired Preview targets must fail.
- **Concurrency and cancellation:** Editor dispatch stays on the owner thread. A deferred capture lets the Editor update loop continue; a Preview rejects a second pending capture. The per-session request ledger distinguishes a retained reply, an in-flight replay and an admitted request whose outcome was evicted; callers should query state rather than retry the last case with a new identity. The current Automation suite exercised deferred replies, replay without re-execution, and rollback of only the disconnected client's uncommitted edit. The MCP reader handles requests serially and does not map `notifications/cancelled` to request cancellation. A live cancellation probe still returned success and wrote the PNG. The MCP `cancel` tool cancels an edit transaction, not an in-flight request.
- **Protocol compatibility:** The demonstrated MCP workflow uses `2025-06-18`. In a separate probe, `initialize` echoed an unknown future version instead of advertising a supported version. Do not infer compatibility with other MCP revisions from the handshake alone.
- **Cold project discovery:** In a fresh copy without an open scene, `scene/scenes` was empty and `scene/assets` returned a persistent asset-reference string, not the live target object accepted by `scene/load-scene-asset`. Calling with the returned string or a persistent ID alone failed. A previously opened project works; a cold-start open-scene path from the discovered asset alone was not established.
- **Coverage limits:** Fixed frame stepping and the session seed support repeatable simulation; they do not promise bitwise determinism across platforms or for scripts that use external time, I/O or a different random source. Linux rendering is unsupported. Physical controllers, Chinese IME, exhaustive disconnect/reload behavior and the inline 16 MiB cutoff were not exercised in the current macOS product demo. The final GUI recording does not include the standalone Player.

For unattended use, the next acceptance should cover two end-to-end cases: open a scene from an asset returned by discovery in a fresh workspace, and cancel a capture before its write commits without disrupting an unrelated request. Keep the asset-to-target conversion on the shared Editor boundary and request cancellation in the MCP transport, rather than adding transport-specific authoring or reusing transaction rollback.

## Validation and CI

- **Windows input reconciliation:** The current runs used Samples `origin/main` (`2ded2acc`), not just the earlier fixture revision `290033cdc2f1108cd47a937e137f300e0a18e3ac`. Git reports the same complete Samples tree (`8edcc3d33179b0efe7bf8a513c53df12086d3cf1`) for both commits. The earlier full stdio/MCP run on Engine `3b522ddd` remains historical.
- **Unified validation (historical):** Run `21c7349897e748578c948c83e5c54e87` was planned at `3b522ddd`, not the current product source. The retained results contain 314 passes, one failure and four not-applicable results; other checks did not finish. Among the passes were the Interactions (55 required cases), Scene (70) and Runtime (73) suites. The first managed failure was the Release Source Link provenance case without CI settings: `ReadSourceLink` found no source-link custom-debug record (`Assert.Single`). All seven provenance cases passed separately under `GitRepositoryConfigurationScope=local`, avoiding the VM's Git URL rewrite. The original run was stopped during native compilation because the workspace no longer matched its frozen inputs; it is not a complete pass.
- **Current-source local delta:** `validate plan --base 3b522ddd` and `validate run` completed for `1b4a7ebb` (plan identity `9586a93f458fbaa05f67685f3ddde5cac147cb4bbaa159a302aebee06ab2f3b2`): all 10 required checks passed, and 82 were outside the affected scope. The checks covered instructions, architecture, four managed builds, compiled API and the Automation, Scripting and Hosting suites. This is delta evidence, not certification of the full branch or native platform matrix.
- **CI:** The [initial macOS ARM64 backend job](https://github.com/Wolfiora/InnoEngine/actions/runs/46453431543/job/141975462647) was canceled before any workflow step: GitHub reported that it could not acquire a hosted runner and noted macOS ARM64 capacity constraints. See [PR #124 checks](https://github.com/Wolfiora/InnoEngine/pull/124/checks) for the live matrix. Pending, canceled and skipped checks are not passes.
