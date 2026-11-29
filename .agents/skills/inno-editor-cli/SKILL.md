---
name: inno-editor-cli
description: Drive the InnoEngine Editor through its shared action and query catalog with the Editor CLI, headless or attached to a running Editor.
---

The Editor CLI (`entry/InnoEngine.Editor.Cli`) talks to the same action and query catalog that the visible Editor uses. Panels, menus and the CLI all submit the same actions, so a CLI result counts as an Editor result. Never edit `.inno`, `.imeta`, `.iasmdef`, `.iscene` or `.iprefab` files directly, and never treat what the UI currently shows as proof that an action is available.

## Connect

- `dotnet run --project entry/InnoEngine.Editor.Cli -- run --project <project> --stdio` opens a windowless Editor. It takes the project write lock, compiles scripts and plugins, and then reads one JSON request per line. A project already open in another Editor is rejected with that Editor's session identity.
- `... -- sessions list` lists running Editors for the same user. `... -- attach --session <id> --stdio` connects to one of them, and requests then run on that Editor's owner thread.
- `--file <request.json>` sends one request (a `batch` is still one request) and exits. Exactly one of `--stdio` and `--file` is required. `--discovery`, `--dotnet` and `--timeout-seconds` are optional.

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

## Persist and verify

Edits stay in memory until an explicit save action such as `editor/save` succeeds. Undo and redo are the `editor/undo` and `editor/redo` actions. To verify a change, query the result, save, close the session, run or attach again, and compare the scene data, persistent IDs, `editor/history` and `editor/diagnostics` with what you expected.
