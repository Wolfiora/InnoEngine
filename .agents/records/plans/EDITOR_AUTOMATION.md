# Editor automation and Preview

[PR #124](https://github.com/Wolfiora/InnoEngine/pull/124) · [Acceptance and evidence](../acceptance/AI_RUNTIME_AUTOMATION.md)

The approved automation plan continues with a single interactive Editor product. `sessions list` and `attach` are independent clients of an existing Editor, not project hosts. A second product mode, hidden-window substitute, compatibility route, and no-login platform requirements are outside scope. The [previous plan](../history/EDITOR_HEADLESS_B.md) is historical.

## Ownership

- Platform roots choose concrete windows, devices and SDK policy. The interactive shell owns frame driving and application shutdown; the project owns its write lease, and the existing authoring catalog, History and runtime sessions remain authoritative.
- Automation owns discovery, same-user connections, request and operation receipts, replay and bounded artifact retention. MCP translates its envelope and tool contracts; it does not own edit execution, file paths, capture state or retirement. Request cancellation stays on the same connection and is independent of edit cancellation.
- Preview owns runtime world, input, frame scheduling, and capture publication. Rendering owns offscreen targets, readback and native retirement; storage owns atomic writes. Pass encoded bytes through the shared result contract, not through file rereads or transport-specific Preview dependencies.
- ProjectTests owns discovery, filter, reports and stable IDs. PlayMode supplies the Preview scope without depending on the runner. Diagnostics and Scene retain their domain owners.

## Acceptance matrix

Pre-removal evidence is historical. Do not count a row as passed until evidence is reconciled against matching inputs.

| ID | Owner | Required result |
|---|---|---|
| ARCH-1 | Tooling | Enforce evaluated project and native boundaries, product deployment closure, and script/Player projections. |
| ARCH-2 | Composition | One catalog for Editor UI and clients; log queries remain independent of panels. |
| ENTRY-1 | Product | Help, session discovery and attach do not acquire the product lease or initialize project or GPU resources. |
| ENTRY-2 | Project | Second Editor cannot acquire the same project's write lease; verify rollback, explicit save, shutdown and reopening. |
| ENTRY-3 | Product | Preserve script diagnostics, generation publication and old Preview/plugin retirement across reload. |
| EDIT-1 | Interactions | Verify Editor, file, stdio, and MCP routes share actions, Undo/Redo, transaction identity and rollback. |
| EDIT-2 | Inspection | Expose serializable property contracts and actionable mismatches; refuse foreign and stale targets. |
| GUI | Interactive | Open the same fixture in the current visible Editor on macOS and Windows. Verify Game View and UI, native focus and DPI, window resources, attached CLI and MCP, and renderer retirement before surface teardown. |
| RUN-1 | PlayMode | Verify isolated Preview worlds, session seeds, pause, stepping and bounded run-until. |
| INPUT-1 | PlayMode | From clients attached to the visible Editor, verify focused Preview pointer, key down/up, and text entry/submission. Reject stale generations, wrong viewports, missing focus, and out-of-range coordinates; switching Preview or disconnecting clears pressed input without disturbing Editor focus. Preserve existing interactive input; no no-login or physical-controller journey is required. |
| AUDIO-1 | Runtime + Product | Preserve scoped Editor/Play audio, Preview isolation, and offline audio functionality. |
| CAP-1 | Preview + Rendering | From a cold project in the visible Editor, query readiness and await capture without a fixed sleep. Verify the submitted frame and output generation agree with receipt dimensions and actual GPU pixels in the 1280×720 fixture (colors, text, orientation, alpha). A second Preview's shader work must not block the target; resize or stop must not publish a stale image. |
| CAP-2 | Capture + Automation | Exercise cancellation both before and after atomic publish, preservation of existing output on precommit cancellation, temporary-file cleanup, rename failure, asynchronous readback retirement, and replay after response loss. Exercise production capture cancellation and close on both platforms. |
| MCP-1 | Adapter | Verify lifecycle negotiation, derived tool schemas, EOF drain, valid stdout and dynamic catalog. |
| MCP-2 | Session + Transport | Verify same-connection, request-specific cancellation, independent edits and disconnect cleanup while another client remains active. |
| ART-1 | Automation + Preview | Verify byte ownership through staging, transfer, replay, quota, expiry, and omission; compare PNG bytes through capture and MCP. |
| TEST-1 | ProjectTests | Verify discovery, filtering, overload IDs, and non-invocation of invalid methods. Editor tests do not create Preview; Play tests borrow one Runtime, UI, and Audio scope for construction and execution, retire on exception or cancellation, and do not change Edit. Verify compiler exclusion of test source, type and runner from Player; independent Player product certification is outside scope. |
| LOG-1 | Diagnostics | Verify cursor-based log/event reads, filtering, clear-on-play, and subscription retirement. |
| RNG-1 | Math + Runtime | Preserve bit-for-bit sequences and runtime-scoped script API. |
| SCENE-1 | Scene | Cold-discover and open a scene asset without rebinding its live target; preserve durable identity and reject stale/foreign targets. |
| SHUT-1 | Product + Backend | Drain request, transaction, Preview and readback ownership before dependency disposal; close the window normally and reopen the project. |
| DOC-1 | Delivery | Reconcile changed XML and guidance with exact matching validation identities, including pending platform evidence. |

Use the repository validation planner for required checks and preserve the first failure. Physical GPU pixel and input verification must state the hardware and platform used. If the session cannot provide the required hardware, record those checks as deferred, not passed.

## Retained acceptance checkpoint

See [post-removal validation](../acceptance/AI_RUNTIME_AUTOMATION.md#post-removal-validation) for the reviewed source and target receipts. The macOS affected plan and Windows architecture/managed shards are accounted for; Windows native builds failed, preventing native checks and a current-source visible journey. The earlier visible FlappyBird runs support only their recorded inputs and observations.

Keep the remaining GUI, CAP-1, CAP-2 and SHUT-1 product observations open at the boundaries listed in the acceptance record. Where the environment cannot observe the required hardware, timing or native order, keep source and component-contract evidence separate from the unverified product result. Resume only the affected acceptance on a supported environment; do not repeat valid managed or historical checkpoints to change their labels.
