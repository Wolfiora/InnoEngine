---
name: inno-editor-cli
description: Drive the InnoEngine Editor through its shared action and query catalog with the Editor CLI, headless or attached to a running Editor.
---

The Editor CLI is part of the Editor product (`entry/InnoEngine.Editor`, run with `dotnet run --project entry/InnoEngine.Editor -- <arguments>` during development). It talks to the same action and query catalog that the visible Editor uses. Panels, menus and the CLI all submit the same actions, so a CLI result counts as an Editor result. Never edit `.inno`, `.imeta`, `.iasmdef`, `.iscene` or `.iprefab` files directly, and never treat what the UI currently shows as proof that an action is available.

## Connect

- `InnoEngine.Editor --headless run --project <project> --stdio` opens the Editor without creating a window or presenting frames. It takes the project write lock, compiles scripts and plugins, and reads one JSON request per line. A project already open in another Editor is rejected. The headless product requires hardware GPU blit and readback and uses an offline audio device. The macOS ARM64 path selects BGFX Metal and `MTLCreateSystemDefaultDevice()` for its windowless device. Windows Headless currently throws `PlatformNotSupportedException` before D3D11 device creation; do not infer a Windows runtime result or universal platform limitation. Physical Apple Silicon/GPU and Windows Session 0 acceptance remain unverified; see the [acceptance ledger](../../records/plans/EDITOR_HEADLESS_B.md).
- `InnoEngine.Editor sessions list` lists running Editors for the same user. `InnoEngine.Editor attach --session <id> --stdio` connects to one of them, and requests then run on that Editor's owner thread.
- `--file <request.json>` sends one request (a `batch` is still one request) and exits. `--mcp` serves the Model Context Protocol over stdio instead of raw requests. Exactly one of `--stdio`, `--file` and `--mcp` is required. `--discovery`, `--dotnet` and `--timeout-seconds` are optional.
- The windowless Editor composes the complete Editor product, including presentation script APIs, so plugin Editor scripts compile exactly as in the visible Editor.

## MCP

The MCP `notifications/cancelled` notification is request-scoped; it cancels only the matching request, not a continuous edit. Use the `cancel` tool with the edit's operation ID to cancel that. Disconnecting rolls back unfinished edits owned by that client, while committed edits remain in shared History. After a lost response, use result with the original request ID; it reads retained receipt metadata without re-executing the mutation. Receipt metadata is shared across connections in the live Editor session, but PNG bytes are connection-owned and retire on disconnect or expiry. If a receipt is Indeterminate, query current state instead of retrying with a new request ID.

`--headless run --project <project> --mcp` and `attach --session <id> --mcp` require `initialize` followed by `notifications/initialized` before tool calls. The tools are `actions`, `describe`, `queries`, `query`, `execute`, `begin`, `commit`, `cancel`, `operation`, `batch`, `events` and `result`. Each result carries the protocol outcome as text; an eligible PNG artifact may be included as an `image` item. Action and query IDs stay dynamic: list them with `actions` and `queries`, never from a fixed list.

## Discover before acting

1. Send `{"operation":"actions"}`. Each descriptor lists `action`, `description`, `area`, `source` (the engine or plugin assembly), `targetContract`, `argumentContract`, `parameterContracts`, `transactional` and the catalog `generation`. Choose actions by `description` and contracts; do not guess from IDs.
2. Send `{"operation":"describe","action":"<id>"}` for one action, and build `arguments` from its `parameterContracts`.
3. Send `{"operation":"queries"}` and then `{"operation":"query","query":"<id>","arguments":...,"offset":0,"count":100}` to read state. `scene/scenes`, `scene/objects`, `scene/properties`, `scene/types`, `scene/assets`, `editor/history`, `editor/diagnostics` and `editor/operations` are typical starting points. Plugins add their own actions and queries to the same lists.

A plugin reload publishes a new `generation`. Rediscover after a reload, and pass `expectedGeneration` when a request must not run against a newer catalog.

## Execute

- `{"operation":"execute","action":"<id>","arguments":...,"targets":[...]}` runs one action. Pass a live reference returned by a query or action unchanged: its `sessionID`, `domain`, `runtimeID` and `persistentID` bind the address to the session that issued it. An address from another session is rejected; do not attach the current session ID to an old address. `scene/assets` reports durable `projectID`, `persistentID` and `typeID`; use its `openTarget` for the current session's `scene/load-scene-asset` action. Inside a `batch`, `{"result":"<step name>","index":0}` refers to an object created by an earlier step.
- Read `status` and `message` on every response. `Succeeded` is a completed request. `Running` means the admitted request still has no outcome; use `result` with its request ID rather than submitting a new request. `NotFound`, `InvalidArguments`, `TargetUnavailable`, `Unavailable`, `Conflict`, `Canceled`, `Indeterminate` and `Failed` are not successful outcomes. Fix the cause or report it; do not retry until a request happens to pass.
- `batch` runs one to one hundred uniquely named `execute` steps of transactional actions in order as one Undo entry. Irreversible steps are rejected before anything runs, and a failed step rolls back the whole batch.
- For a continuous edit, send `begin` with a `name`, then `execute` requests that carry the returned `data.operationID`, then `commit` or `cancel`. `begin` and `operation` can return `Succeeded` while the edit is still active; `data.status` describes the edit snapshot. `editor/operations` shows edits owned by other clients, which you may observe but not cancel. Disconnecting, reloading plugins or closing the host rolls back unfinished edits.

## Run worlds

- Three worlds exist: the Edit world, isolated previews (`preview/start`, any number, owned by the starting client) and Play Mode (`play-mode/enter`, one per Editor). Each has its own identity `domain`, and `scene/*` queries read all of them through the same references; `persistentID` matches across worlds, `domain` and `runtimeID` do not.
- Preview worlds are read-only for authoring actions. Play Mode edits are allowed and undoable inside Play, never mark the Scene dirty and cannot be saved; `play-mode/exit` discards them and restores the Edit world unchanged.
- `play-mode/enter` and `preview/start` take an optional `randomSeed`; game scripts that use `InnoEngine.Core.Random` then repeat exactly. `play-mode/state` reports the state, pause, frame count, last failure, actual seed, current Game View `outputGeneration` and Play scene references.
- Drive time explicitly: pause, then `preview/step` or `play-mode/step` with `{"frames":n}` simulates n fixed-delta frames. `runtime/run-until` steps a target's world until one of its `scene/properties` values satisfies `comparison` (`Equal`, `NotEqual`, `Greater`, `GreaterOrEqual`, `Less`, `LessOrEqual`) against JSON `value`, bounded by `maxFrames` and `timeoutSeconds`, and leaves the world paused.
- `runtime/input` takes a renderer-owned `outputGeneration` from the target's latest query (`play-mode/state` for Play Mode or `play/previews` for a Preview). Explicitly send `FocusAcquire` with that nonzero generation before ordinary input; `FocusRelease` needs no generation. Ordinary `kind` values are `KeyDown`, `KeyUp`, `PointerMove`, `PointerDown`, `PointerUp`, `Scroll`, `Text`, `GamepadConnect`, `GamepadValue` and `GamepadDisconnect`, with `key`, `button`, `x`, `y`, `text`, `gamepad`, `control` and `value` as that kind needs. A resize or output replacement invalidates the old generation and virtual focus; query again, reacquire focus and send the new generation. Input is read by game code on the next stepped frame and never needs window focus.

## Logs, events and tests

- In a `[PlayTest]` callback, `PlayTestContext.outputGeneration` is the scoped Preview's current renderer generation. Use `Input` with `EditorRuntimeInputKind.FocusAcquire` and that generation before ordinary input; the key helpers use the current generation but never acquire focus.
- `editor/logs` takes `{"afterSequence":n,"minimumLevel":"Warn"}` and returns Console entries with source location, stack trace and session. Read it after every compile, Play step or test run instead of assuming success.
- `{"operation":"events","after":cursor,"kinds":["action","play-mode","test"],"count":100}` returns journal records (`cursor`, `kind`, `utcTime`, `name`, `status`, `values`) and `nextCursor`. `gap` is true when older events were discarded; re-query state instead of trusting the missing interval.
- Project and plugin tests live in `*.test.cs` files, compile with Editor scripts and never ship in a Player. `[EditorTest]` methods take an `EditorTestContext`; `[PlayTest(randomSeed = n)]` methods take a `PlayTestContext` that runs a paused, seeded preview copy with `Step`, `Input`, `KeyDown` and `KeyUp`. `test/list` discovers them, `test/run` with `{"filter":"..."}` runs them outside Play Mode and returns `total`, `passed` and `failed`, and `test/results` returns messages and stack traces.

## Compose edits

`scene/duplicate-game-object` copies subtrees with new identities, remapping references inside the subtree and keeping outside references. `scene/copy-component-values` copies the first target component's serialized values onto the remaining targets of the same type. `scene/set-properties` applies `{"assignments":[...]}` in order, so an earlier assignment can reveal a conditional property. Each is one Undo entry and changes nothing when any part fails.

## Inspect preview images

Receipt metadata can be queried from another connection, but image bytes remain limited to the producing connection and expire.

`preview/start`, `preview/render` and `preview/step` drive an isolated Play preview. `preview/render` without `pixelWidth` and `pixelHeight` uses the reference size in the project's Game presentation settings. `preview/capture` targets a preview owned by the same connection and takes `{"path":"<absolute path>.png"}`. It waits for the rendered output to settle, reads the frame back from the GPU and writes an RGBA PNG atomically. The result's `values` carry `path`, `mimeType`, `width` and `height`. Do not poll or advance frames for a capture. The image may be saved without being returned inline under the artifact budgets. `result` retrieves a retained outcome without repeating the operation; replayed bytes are available only to the producing connection and expire. After a lost or indeterminate response, use `result` or query current state rather than repeating a mutation with a new request identity.

## Persist and verify

Edits stay in memory until an explicit save action such as `editor/save` succeeds. Undo and redo are the `editor/undo` and `editor/redo` actions. To verify a change, query the result, save, close the session, run or attach again, and compare the scene data, persistent IDs, `editor/history` and `editor/diagnostics` with what you expected.
