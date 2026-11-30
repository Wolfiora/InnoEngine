---
name: inno-editor-cli
description: Drive the InnoEngine Editor through its shared action and query catalog with the Editor CLI, headless or attached to a running Editor.
---

The Editor CLI (`entry/InnoEngine.Editor.Cli`) talks to the same action and query catalog that the visible Editor uses. Panels, menus and the CLI all submit the same actions, so a CLI result counts as an Editor result. Never edit `.inno`, `.imeta`, `.iasmdef`, `.iscene` or `.iprefab` files directly, and never treat what the UI currently shows as proof that an action is available.

## Connect

- `dotnet run --project entry/InnoEngine.Editor.Cli -- run --project <project> --stdio` opens a windowless Editor. It takes the project write lock, compiles scripts and plugins, and then reads one JSON request per line. A project already open in another Editor is rejected with that Editor's session identity.
- `... -- sessions list` lists running Editors for the same user. `... -- attach --session <id> --stdio` connects to one of them, and requests then run on that Editor's owner thread.
- `--file <request.json>` sends one request (a `batch` is still one request) and exits. `--mcp` serves the Model Context Protocol over stdio instead of raw requests. Exactly one of `--stdio`, `--file` and `--mcp` is required. `--discovery`, `--dotnet` and `--timeout-seconds` are optional.
- The windowless Editor composes the complete Editor product, including presentation script APIs, so plugin Editor scripts compile exactly as in the visible Editor. It never opens a window or draws UI.

## MCP

`run --project <project> --mcp` and `attach --session <id> --mcp` expose one MCP tool per protocol operation: `actions`, `describe`, `queries`, `query`, `execute`, `begin`, `commit`, `cancel`, `operation` and `batch`. Tool arguments are the request fields of that operation without `operation` or `sessionID`. Each result carries the unchanged protocol response as text, and `isError` is true unless its `status` is `Succeeded` or `Running`. Action and query IDs stay dynamic: list them with the `actions` and `queries` tools, never from a fixed list.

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

## Inspect preview images

`preview/start`, `preview/render` and `preview/step` drive an isolated Play preview. `preview/capture` targets a preview owned by the same client and takes `{"path":"<absolute path>.png"}`. It reads the last rendered frame back from the GPU and writes an RGBA PNG atomically. Poll the `play/previews` query until `captureState` is `Completed` or `Failed`; `captureFailure` explains a failure. Capture requires a rendering host, so it is available when attached to a visible Editor and reports `Unavailable` in the windowless Editor. Retiring the preview cancels a pending capture.

## Persist and verify

Edits stay in memory until an explicit save action such as `editor/save` succeeds. Undo and redo are the `editor/undo` and `editor/redo` actions. To verify a change, query the result, save, close the session, run or attach again, and compare the scene data, persistent IDs, `editor/history` and `editor/diagnostics` with what you expected.
