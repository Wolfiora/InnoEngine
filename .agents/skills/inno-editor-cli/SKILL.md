---
name: inno-editor-cli
description: Drive the InnoEngine Editor through its shared action and query catalog with the Editor CLI, headless or attached to a running Editor.
---

The Editor CLI (`entry/InnoEngine.Editor.Cli`) talks to the same action and query catalog that the visible Editor uses. Panels, menus and the CLI all submit the same actions, so a CLI result counts as an Editor result. Never edit `.inno`, `.imeta`, `.iasmdef`, `.iscene` or `.iprefab` files directly, and never treat what the UI currently shows as proof that an action is available.

## Connect

- `dotnet run --project entry/InnoEngine.Editor.Cli -- run --project <project> --stdio` opens a windowless Editor. It takes the project write lock, compiles scripts and plugins, and then reads one JSON request per line. A project already open in another Editor is rejected with that Editor's session identity.
- `InnoEngine.Editor --headless run --project <project> --stdio` (or `--mcp`) runs the same CLI inside the platform Editor product. Every Edit, Preview and Play session then has the complete default engine (input, storage, text, game UI, animation, muted audio and rendering) like the visible Editor. Rendering uses a hidden window that never shows or draws Editor UI. Use it when a game uses Canvas or other platform-backed services; the plain CLI composes only input and storage and reports `No active 'ui' execution scope` for such games.
- `... -- sessions list` lists running Editors for the same user. `... -- attach --session <id> --stdio` connects to one of them, and requests then run on that Editor's owner thread.
- `--file <request.json>` sends one request (a `batch` is still one request) and exits. `--mcp` serves the Model Context Protocol over stdio instead of raw requests. Exactly one of `--stdio`, `--file` and `--mcp` is required. `--discovery`, `--dotnet` and `--timeout-seconds` are optional.
- The windowless Editor composes the complete Editor product, including presentation script APIs, so plugin Editor scripts compile exactly as in the visible Editor. It never opens a window or draws UI.

## MCP

`run --project <project> --mcp` and `attach --session <id> --mcp` expose one MCP tool per protocol operation: `actions`, `describe`, `queries`, `query`, `execute`, `begin`, `commit`, `cancel`, `operation`, `batch` and `events`. Tool arguments are the request fields of that operation without `operation` or `sessionID`. Each result carries the unchanged protocol response as text, and `isError` is true unless its `status` is `Succeeded` or `Running`. Action and query IDs stay dynamic: list them with the `actions` and `queries` tools, never from a fixed list.

## Discover before acting

1. Send `{"operation":"actions"}`. Each descriptor lists `action`, `description`, `area`, `source` (the engine or plugin assembly), `targetContract`, `argumentContract`, `parameterContracts`, `transactional` and the catalog `generation`. Choose actions by `description` and contracts; do not guess from IDs.
2. Send `{"operation":"describe","action":"<id>"}` for one action, and build `arguments` from its `parameterContracts`.
3. Send `{"operation":"queries"}` and then `{"operation":"query","query":"<id>","arguments":...,"offset":0,"count":100}` to read state. `scene/scenes`, `scene/objects`, `scene/properties`, `scene/types`, `scene/assets`, `editor/history`, `editor/diagnostics` and `editor/operations` are typical starting points. Plugins add their own actions and queries to the same lists.

A plugin reload publishes a new `generation`. Rediscover after a reload, and pass `expectedGeneration` when a request must not run against a newer catalog.

## Execute

- `{"operation":"execute","action":"<id>","arguments":...,"targets":[...]}` runs one action. Targets are the stable references returned by queries (`domain`, `runtimeID`, `persistentID`). Inside a `batch`, `{"result":"<step name>","index":0}` refers to an object created by an earlier step.
- Read `status` and `message` on every response. `Succeeded` and `Running` mean the request was accepted. `NotFound`, `InvalidArguments`, `TargetUnavailable`, `Unavailable`, `Conflict`, `Canceled` and `Failed` report the reason it was refused. Fix the cause or report it; do not retry until a request happens to pass.
- `batch` runs one to one hundred uniquely named `execute` steps of transactional actions in order as one Undo entry. Irreversible steps are rejected before anything runs, and a failed step rolls back the whole batch.
- For a continuous edit, send `begin` with a `name`, then `execute` requests that carry the returned `operationID`, then `commit` or `cancel`. `operation` reads the edit's state. `editor/operations` shows edits owned by other clients, which you may observe but not cancel. Disconnecting, reloading plugins or closing the host rolls back unfinished edits.

## Run worlds

- Three worlds exist: the Edit world, isolated previews (`preview/start`, any number, owned by the starting client) and Play Mode (`play-mode/enter`, one per Editor). Each has its own identity `domain`, and `scene/*` queries read all of them through the same references; `persistentID` matches across worlds, `domain` and `runtimeID` do not.
- Preview worlds are read-only for authoring actions. Play Mode edits are allowed and undoable inside Play, never mark the Scene dirty and cannot be saved; `play-mode/exit` discards them and restores the Edit world unchanged.
- `play-mode/enter` and `preview/start` take an optional `randomSeed`; game scripts that use `InnoEngine.Core.Random` then repeat exactly. `play-mode/state` reports the state, pause, frame count, last failure, actual seed and Play scene references.
- Drive time explicitly: pause, then `preview/step` or `play-mode/step` with `{"frames":n}` simulates n fixed-delta frames. `runtime/run-until` steps a target's world until one of its `scene/properties` values satisfies `comparison` (`Equal`, `NotEqual`, `Greater`, `GreaterOrEqual`, `Less`, `LessOrEqual`) against JSON `value`, bounded by `maxFrames` and `timeoutSeconds`, and leaves the world paused.
- `runtime/input` injects one virtual device event into the target world: `kind` is `KeyDown`, `KeyUp`, `PointerMove`, `PointerDown`, `PointerUp`, `Scroll`, `Text`, `GamepadConnect`, `GamepadValue` or `GamepadDisconnect`, with `key`, `button`, `x`, `y`, `text`, `gamepad`, `control` and `value` as that kind needs. Input is read by game code on the next stepped frame and never needs window focus.

## Logs, events and tests

- `editor/logs` takes `{"afterSequence":n,"minimumLevel":"Warn"}` and returns Console entries with source location, stack trace and session. Read it after every compile, Play step or test run instead of assuming success.
- `{"operation":"events","after":cursor,"kinds":["action","play-mode","test"],"count":100}` returns journal records (`cursor`, `kind`, `utcTime`, `name`, `status`, `values`) and `nextCursor`. `gap` is true when older events were discarded; re-query state instead of trusting the missing interval.
- Project and plugin tests live in `*.test.cs` files, compile with Editor scripts and never ship in a Player. `[EditorTest]` methods take an `EditorTestContext`; `[PlayTest(randomSeed = n)]` methods take a `PlayTestContext` that runs a paused, seeded preview copy with `Step`, `Input`, `KeyDown` and `KeyUp`. `test/list` discovers them, `test/run` with `{"filter":"..."}` runs them outside Play Mode and returns `total`, `passed` and `failed`, and `test/results` returns messages and stack traces.

## Compose edits

`scene/duplicate-game-object` copies subtrees with new identities, remapping references inside the subtree and keeping outside references. `scene/copy-component-values` copies the first target component's serialized values onto the remaining targets of the same type. `scene/set-properties` applies `{"assignments":[...]}` in order, so an earlier assignment can reveal a conditional property. Each is one Undo entry and changes nothing when any part fails.

## Inspect preview images

`preview/start`, `preview/render` and `preview/step` drive an isolated Play preview. `preview/render` without `pixelWidth` and `pixelHeight` renders at the reference size of the project's Game presentation settings (`Project/Player/Presentation`), the frame Game View and Players use; pass both only to inspect another resolution. `preview/capture` targets a preview owned by the same client and takes `{"path":"<absolute path>.png"}`. It reads the last rendered frame back from the GPU and writes an RGBA PNG atomically. Poll the `play/previews` query until `captureState` is `Completed` or `Failed`; `captureFailure` explains a failure. Capture requires a rendering host: it is available in `InnoEngine.Editor --headless` and when attached to a visible Editor, and reports `Unavailable` in the plain CLI. Render the preview first, then wait until `play/previews` reports `outputReady` before capturing; a windowless host advances frames only between requests. Textures can stream in over the first frames after `preview/start`, so let the Editor run a few frames before judging an image. Retiring the preview cancels a pending capture.

## Persist and verify

Edits stay in memory until an explicit save action such as `editor/save` succeeds. Undo and redo are the `editor/undo` and `editor/redo` actions. To verify a change, query the result, save, close the session, run or attach again, and compare the scene data, persistent IDs, `editor/history` and `editor/diagnostics` with what you expected.
