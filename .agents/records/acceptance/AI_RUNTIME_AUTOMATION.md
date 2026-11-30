# AI runtime automation

[Plan](../plans/AI_RUNTIME_AUTOMATION.md) · [Current acceptance](current.md)

## Scope and status

The approved plan runs on `feat/ai-runtime-automation`, rebased on `master` after PR #123. Phases 1-9 are committed. Phase 10 (integration acceptance) is **in progress**; the outstanding items are listed at the end. No issue is closed.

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
| `9964242a` | 10 | `preview/capture` is one awaited request: it renders when needed, waits for compiled shader and texture artifacts and three settled frames, reads back and writes the PNG, then returns `path`, `mimeType`, `width`, `height`; a 60 second bound names the unfinished stage. Deferred actions stay admitted in the request ledger (`result` reports Running) and reply on their connection. MCP appends the PNG as image content. Scripting 85/85, Automation 17/17. |
| `fb3639ab` | 10 | `entry/InnoEngine.Editor.Cli` is removed; `InnoEngine.Editor --headless run`, `attach` and `sessions` serve the shared CLI. Automation integration 7/7 against the platform Editor, Architecture integration 475/475 (DocumentationPublication needs Python 3.12 on PATH). |

## Practical FlappyBird runs (macOS ARM64, `5142b3f4`)

Headless platform Editor over stdio, Samples `807299b`:

- Discovery, `scene/scenes`, `preview/start {randomSeed:7}`, `scene/objects`, `scene/properties`, `runtime/input` Space, `preview/step`, `runtime/run-until localPosition.y` all Succeeded.
- `scene/set-property` on a Preview object: Unavailable, "The target does not belong to an editable serialized scene."
- Unsatisfied bound: "Property 'localPosition.y' was -4.855 after 30 frames without satisfying Greater 1000."
- A Preview reference after `preview/stop`: "The exact target is unavailable in this Editor session."
- `test/run` FlappyBird: 2/2 Play tests passed with seed 7; `editor/logs` and `events` returned the session's records.
- The same flow over MCP: `initialize`, `tools/list` (11 tools), query, execute, events and tests succeeded; failed statuses set `isError`.

The removed lightweight `InnoEngine.Editor.Cli` could not run FlappyBird Play tests because it composed only input and storage for runtime worlds ("No active 'ui' execution scope"); `fb3639ab` removed it.

Attached CLI against the visible Editor at `5142b3f4`: `preview/capture` reached `Completed` three times. Those PNGs were 720×1280 because the demonstration script passed portrait dimensions; they are superseded below.

## Headless rendering (macOS ARM64 Metal, `5ce3980e`)

`InnoEngine.Editor --headless run --project FlappyBird --stdio`, `preview/start {randomSeed:7}`, `preview/render {}`, Space through `runtime/input`, `preview/step`, then `preview/capture` after `play/previews` reported `outputReady`: three captures Completed as 1280×720 RGBA PNGs of the title, flight and game-over frames with real scene and Canvas pixels. Before the hidden window, the same flow wrote fully transparent PNGs.

Visible Editor at `a35f9ca4`: attached `test/run` passed FlappyBird 2/2; before that fix the visible Editor failed `SpaceStartsARun` with "Runtime session … is still draining owned work".

## One-call capture (macOS ARM64 Metal, `fb3639ab`)

Headless stdio, FlappyBird at Samples `2ded2ac`, `preview/start {paused, randomSeed:7}` with no `preview/render` and no polling: the first `preview/capture` Succeeded after 2.08 s with the complete title frame (scene, pipes, bird and Canvas panel) at 1280×720; captures after flaps and after 300 frames returned in 0.18 s and 0.23 s with the flight and GAME OVER frames. A relative path was InvalidArguments; a capture after `preview/stop` reported that the exact target is unavailable. Over MCP the same capture Succeeded in 1.96 s with `isError: false` and one `image/png` content item byte-identical to the file.

## Outstanding

- Linux has no supported platform window; headless rendering there is out of scope.
- Windows x64 acceptance of this branch (the recorded 90-pass result belongs to PR #123 heads).
- Visible Editor recording of the final head (the recording at `5142b3f4` shows the earlier 1/2 `test/run` failure).
- Unified validation of the final head, and CI.
- Physical controllers and Chinese IME are not covered.
