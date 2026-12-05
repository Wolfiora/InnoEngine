# Windowless GPU Editor and Automation architecture

Historical record only. The windowless product was removed from the approved scope before delivery. Use the [retained automation plan](../plans/EDITOR_AUTOMATION.md) for current requirements. The ledger below preserves earlier checkpoints; none establishes acceptance of the retained product.

| Input | Identity |
|---|---|
| Reviewed Engine baseline | `a51e07d1` |
| [Approved design](https://app.devin.ai/attachments/8f28ca65-8e0b-4469-8e4a-6a982e56c522/innoengine-headless-b-architecture-plan.md) | SHA-256 `0eba0076e840e16a6f4ebae45354db4386e1b2a2afb855d56c680632a64920f2` |

## Architecture gates

- One executable, authoring pipeline, action/query catalog, History and Preview lifecycle owner. Attach and discovery do not open a project or initialize product resources.
- Real GPU with no native window, surface, drawable, swap chain or Present. Physical hosts must run before interactive login; no hidden-window, null-renderer or software fallback.
- Protocol adapters consume neutral inputs and artifacts. Never special-case business IDs, re-read artifact paths, or turn request cancellation into transaction cancellation.
- Keep platform SDK policy, project leases, neutral product lifecycle, interactive shell, tests, diagnostics, mathematics and Scene target validation with their respective owners.
- Enforce evaluated references, effective product closure, script exports, native resources, owner-thread transitions, cancellation/commit races, rollback and cleanup. No compatibility layers or test backdoors.

## Acceptance ledger

Progress counts rows that passed on matching inputs. Partial, failed, unavailable and historical evidence do not count. Reconcile with the [acceptance record](../acceptance/AI_RUNTIME_AUTOMATION.md).

| Plan ID | Owner | Required result | Status |
|---|---|---|---|
| ARCH-1 | Tooling | Enforced project/solution, native, and script dependency boundaries | Partial: current delta passed both compiled API checks (managed and native) and the supported native shard (23/23 owner checks). Full two-platform/native matrix acceptance remains outstanding. |
| ARCH-2 | Composition | One extensible catalog; panels not required for logs | Partial: shared catalog and panel-free logs checked; current GUI/external extension comparison outstanding. |
| ENTRY-1 | Product | Help, list and attach initialize no product resources | Partial: routing and attached IPC covered; deployed-process resource tracing outstanding. |
| ENTRY-2 | Project | Project lease, rollback, explicit save and restart | Partial: lease refusal, rollback and reopening covered locally; two-product contention outstanding. |
| ENTRY-3 | Product | Script diagnostics, generation publication and reload retirement | Partial: candidate refusal and Preview retirement tested locally; deployed-product reload outstanding. |
| EDIT-1 | Interactions | GUI and external editing, rollback, Undo/Redo | Partial: reversible actions and rollback covered; current GUI, file, stdio and MCP comparison outstanding. |
| EDIT-2 | Inspection | Serializable-property inspection and actionable refusals | Partial: structured, hidden, foreign and stale reference cases covered locally; current product script-property probe outstanding. |
| MAC-B | macOS + Backend | Physical Apple Silicon, no login since boot, real Metal GPU and no presentation | Partial: local native preparation and no-window Metal/BGFX lifecycle pass; earlier disk/Shaderc failures remain preserved. Physical no-login evidence is still missing. |
| WIN-B | Windows + Backend | Physical Windows x64 Session 0, no login since boot, real hardware D3D11 and no presentation | Blocked in the current supported composition: Windows Headless throws `PlatformNotSupportedException` before D3D11 device creation. This is not a claim that Windows is universally unsupported. No Windows runtime, physical GPU or rebooted Session 0 evidence is available. |
| GPU-NEG | Native | Unsupported capabilities fail without a hidden surface or software fallback | Partial: factory-only backend inference and explicit mismatch rejection are covered; Windows D3D11 creation enumerates hardware adapters and BGFX strictly checks backend, vendor, and adopted context. The deployed Windows negative/runtime matrix remains outstanding. |
| GUI | Interactive | Two-platform visual and input regression; macOS screenshot and video | Unrun on current inputs; the recorded visual evidence below the acceptance history is for earlier binaries. |
| RUN-1 | PlayMode | Seed, pause, stepping, run-until and world isolation | Partial: current managed suite passed 156/156. The compiled CLI PlayTest verifies scoped input and Game consumption; physical windowless-platform acceptance remains outstanding. |
| INPUT-1 | PlayMode | Windowless virtual pointer, keys and text through game UI | Partial: the compiled CLI PlayTest rejects zero/stale generations and valid-generation ordinary KeyDown before FocusAcquire, then verifies focus, KeyDown/KeyUp and stepped Game consumption. Physical Canvas and Interactive connected-gamepad verification remain outstanding. Earlier 154/155 failure is historical, not current. |
| AUDIO-1 | Runtime + Product | Offline sound and correctly scoped Play tests | Partial: native MiniAudio passed 14/14; decoded WAV samples and Edit/Preview gain isolation are verified with separate real offline owners through Preview and Edit RuntimeSessions. No project-test RenderAudio API remains; Player-product and event evidence are outstanding. |
| CAP-1 | Preview + Rendering | Target-generation-aware GPU readback and once-awaited capture | Partial: managed regressions cover exact-output readiness, successful frame submission, resize, stale-frame rejection, one awaited result, and pending Preview capture drained after an ordinary failed business EndFrame. Preserved RED/GREEN logs: `retirement-red-green-1796168249-pre-fix.log` and `retirement-red-green-1796168249-current.log`. A real pipe disconnect cancels a controlled pending readback and releases Preview and capture textures without publishing a PNG. Physical GPU pixels are unverified. |
| CAP-2 | Capture + Automation | Cancellation racing atomic publish and accurate terminal receipts | Partial: owned staging and one commit decision are tested locally; deployed receipt races and physical GPU retirement outstanding. |
| MCP-1 | Adapter | Negotiated protocol lifecycle, derived tool contract and valid stdout | Partial: attached tests cover early-call gating, version negotiation, schemas and flushing deferred replies after stdin EOF; deployed client journey outstanding. |
| MCP-2 | Session+Transport | Connection-owned request cancellation and independent edit transactions | Partial: typed cancellation, saturated queue control and nonterminal deferred requests exercised over IPC. Open edits return completed request receipts without ending the edit; replay preserves the edit identity. A closed connection keeps only its dispatcher while later pumps or host shutdown retry client release. The integrated regression verifies that a second real pipe replies while the first client's Preview and readback are still retiring (CAP-1). Deployed demonstration outstanding. |
| ART-1 | Store | Stable typed bytes, ownership, budgets, replay and retirement | Partial: controlled Preview PNG file/pipe/replay parity, 16 MiB raw artifact transfer, host and connection saturation, expiry, slow/disconnected readers, and terminal serialization failure are covered. The current physical FlappyBird capture/file/MCP comparison remains outstanding. |
| TEST-1 | ProjectTests | Project tests and Player exclusion; Preview-scoped execution | Partial: matching local checks verify empty discovery and unmatched filters fail with zero totals, invalid declarations (including compiler-generated async void methods) are rejected without invocation, and valid static Editor/Play tests run. The earlier compiled CLI scoped PlayTest passed in Automation Integration. Final Player projection and the full two-platform product journey remain outstanding. |
| LOG-1 | Diagnostics | Diagnostics owns logs and preserves clear-on-play | Partial: panel-free query and retained active diagnostics tested; reload subscription and journal coverage outstanding. |
| RNG-1 | Math/Runtime | Core stream preserves bit-level sequences and Runtime scope/API | Passed locally: Core Mathematics 25/25; RuntimeRandomTests 2/2 |
| SCENE-1 | Scene | Cold-start discover/open, durable identity and invalid-target refusals | Partial: `SceneAssetSnapshot.projectID` namespaces durable asset/type metadata for rediscovery; Apply and Undo refresh it via `IProjectSettingsLookup` without invalidating the same-session live `openTarget`. Invalid identity is repairable. The CLI roundtrips the returned live target; `LoadSceneAssetCommand` revalidates it against the current catalog, not an old ProjectID namespace. Cross-session and stale catalog target rejection are covered, including same-path `.imeta` replacement. A same-path replacement to a different registered type and the two-platform IPC journey remain outstanding. |
| SHUT-1 | Product+Backend | Drain, dependency disposal, rollback, cleanup and reopening | Partial: managed cleanup/rollback and BGFX pre-/post-init dependent-device retry through the process lease are covered; native shutdown-failure injection, broader drain order and failing-driver paths remain unverified. |
| DOC-1 | Delivery | Rule, validation, product guidance and evidence reconciliation | Partial: on frozen source/test tree `214817c9b07691c10ee3ee34d53833103dc979c88a3a4790a364705f670519b9` (base `7978e157`), the integrated pipe delta passed four required checks: two architecture and two managed, with 85 NotApplicable and no native shard selected. Application passed 159 cases. Historical tree `2065654ee6264cc67541ea6c06b17901f47a8f16456170ab8d96747c636f6789` (base `e96fbf46`) passed 23 required checks (2 architecture-shard including native compiled API, 8 native, 13 managed including managed compiled API) with 78 NotApplicable. The earlier `917097f7…` delta passed 95 required checks. These deltas do not constitute formal acceptance of the full pull-request matrix; broader plan-ID acceptance and external authored Docs content remain separate. |

## Windows BGFX source/config evidence (2026-12-01, Engine base `716086f69f61544baddef9620f74ca816dab6676`)

The prepared Editor products deploy these configuration-specific BGFX binaries:

| Configuration | Deployed DLL | Size | SHA-256 | Effective `BGFX_CONFIG_DEBUG` |
|---|---|---:|---|---|
| Debug | `entry/InnoEngine.Editor/bin/Debug/net10.0/native/bgfx/windows-x64/bgfx-shared-lib-debug.dll` | 7,088,640 bytes | `40296d041672f36846bb3c020ba60ded9ef19fe9327b17ffc002cdcf7f7bc4c5` | `1` (`_DEBUG`, `BX_CONFIG_DEBUG=1`) |
| Release | `entry/InnoEngine.Editor/bin/Release/net10.0/native/bgfx/windows-x64/bgfx-shared-lib-release.dll` | 1,163,264 bytes | `30bc6abec55de220cc6c2e33233ed1d90ec5d9937786ffd1c922d167744c973d` | `0` (`NDEBUG`, `BX_CONFIG_DEBUG=0`) |

`bgfx.cs:10-24` selects the corresponding library and `Deployment.index` records the deployed mapping. The native preparation logs show the configuration-specific D3D11 build defines; `extern/bgfx/src/bgfx_p.h:11-15` maps `BGFX_CONFIG_DEBUG` from `BX_CONFIG_DEBUG`.

Historical source inspection of the D3D11 implementation found that, if reached, BGFX calls `MakeWindowAssociation` with a null HWND (`extern/bgfx/src/renderer_d3d11.cpp:1160-1163`); Debug `DX_CHECK` asserts on a failed HRESULT, while Release does not propagate that call's HRESULT and flushes when no swap chain exists (`renderer_d3d.h:73-80,100-105`; `renderer_d3d11.cpp:2378-2416`). The current Windows Headless composition throws before `WindowsX64D3D11WindowlessDevice` construction, so this implementation path is unreachable in the currently supported Headless route. These source facts do not establish physical-GPU runtime proof.

The historical VM inspection exposed `IddSampleDriver Device` and `Microsoft Basic Display Adapter`, not an eligible physical D3D11 GPU; Session 0 `services` was disconnected and Administrator was active in Session 1. An independent Session 1 DXGI repro returned `S_OK` with NULL HWND for zero and nonzero flags; that does not change the separate BGFX source observation. Session 0 was not tested. Physical no-login and Session 0 runs are no longer requirements.

## Evidence prerequisites

The current macOS environment is a VM with an active user console. It can provide development and regression evidence, not the physical no-login Metal acceptance row. Physical Windows Session 0 and Apple Silicon service execution availability remains to be established. Existing hidden-window artifacts are historical and cannot certify B.
