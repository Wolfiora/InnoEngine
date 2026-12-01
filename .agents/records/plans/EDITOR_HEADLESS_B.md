# Windowless GPU Editor and Automation architecture

Status: partial implementation and verification; not certified as Headless B. Single delivery in [PR #124](https://github.com/Wolfiora/InnoEngine/pull/124), on `feat/ai-runtime-automation`. No separate release, new branch, merge, or adjacent repository changes.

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
| ARCH-1 | Tooling | Enforced project/solution, native, and script dependency boundaries | Partial: evaluated source references; complete compiled API and native matrix outstanding. |
| ARCH-2 | Composition | One extensible catalog; panels not required for logs | Partial: shared catalog and panel-free logs checked; current GUI/external extension comparison outstanding. |
| ENTRY-1 | Product | Help, list and attach initialize no product resources | Partial: routing and attached IPC covered; deployed-process resource tracing outstanding. |
| ENTRY-2 | Project | Project lease, rollback, explicit save and restart | Partial: lease refusal, rollback and reopening covered locally; two-product contention outstanding. |
| ENTRY-3 | Product | Script diagnostics, generation publication and reload retirement | Partial: candidate refusal and Preview retirement tested locally; deployed-product reload outstanding. |
| EDIT-1 | Interactions | GUI and external editing, rollback, Undo/Redo | Partial: reversible actions and rollback covered; current GUI, file, stdio and MCP comparison outstanding. |
| EDIT-2 | Inspection | Serializable-property inspection and actionable refusals | Partial: structured, hidden, foreign and stale reference cases covered locally; current product script-property probe outstanding. |
| MAC-B | macOS + Backend | Physical Apple Silicon, no login since boot, real Metal GPU and no presentation | Partial: local native preparation and no-window Metal/BGFX lifecycle pass; earlier disk/Shaderc failures remain preserved. Physical no-login evidence is still missing. |
| WIN-B | Windows + Backend | Physical Windows x64 Session 0, no login since boot, real hardware D3D11 and no presentation | Blocked: the Windows factory now enumerates hardware adapters and creates an explicit D3D11 device, but BGFX no-backbuffer initialization still reaches DXGI window association in Session 0. An alternative native integration and physical Session 0 evidence remain outstanding; the SDK rejects Windows-x64 builds on this macOS/arm64 host. |
| GPU-NEG | Native | Unsupported capabilities fail without a hidden surface or software fallback | Partial: factory-only backend inference and explicit mismatch rejection are covered; Windows D3D11 creation enumerates hardware adapters and BGFX strictly checks backend, vendor, and adopted context. The deployed Windows negative/runtime matrix remains outstanding. |
| GUI | Interactive | Two-platform visual and input regression; macOS screenshot and video | Unrun on current inputs; the recorded visual evidence below the acceptance history is for earlier binaries. |
| RUN-1 | PlayMode | Seed, pause, stepping, run-until and world isolation | Partial: managed behavior checked; native Preview sample output is verified through existing RuntimeSession/AudioRuntime capabilities, not a new project-test API. Broader PlayTest/product and windowless platform acceptance remains outstanding. |
| INPUT-1 | PlayMode | Windowless virtual pointer, keys and text through game UI | Partial: routing and input retirement covered locally; physical Canvas verification outstanding. |
| AUDIO-1 | Runtime + Product | Offline sound and correctly scoped Play tests | Partial: native MiniAudio passed 14/14; decoded WAV samples and Edit/Preview gain isolation are verified with separate real offline owners through Preview and Edit RuntimeSessions. No project-test RenderAudio API remains; Player-product and event evidence are outstanding. |
| CAP-1 | Preview + Rendering | Target-generation-aware GPU readback and once-awaited capture | Partial: managed regressions cover exact-output readiness, successful frame submission, resize, stale-frame rejection, and one awaited result. Physical GPU pixels are unverified. |
| CAP-2 | Capture + Automation | Cancellation racing atomic publish and accurate terminal receipts | Partial: owned staging and one commit decision are tested locally; deployed receipt races and physical GPU retirement outstanding. |
| MCP-1 | Adapter | Negotiated protocol lifecycle, derived tool contract and valid stdout | Partial: attached tests cover early-call gating, version negotiation, schemas and flushing deferred replies after stdin EOF; deployed client journey outstanding. |
| MCP-2 | Session+Transport | Connection-owned request cancellation and independent edit transactions | Partial: typed cancellation, saturated queue control and nonterminal deferred requests exercised over IPC. Open edits return completed request receipts without ending the edit; replay preserves the edit identity. Deployed demonstration outstanding. |
| ART-1 | Store | Stable typed bytes, ownership, budgets, replay and retirement | Partial: owned bytes, oversized receipt, disconnect replay and per-connection budget saturation covered over IPC; host-wide saturation, timed expiry and real PNG parity outstanding. |
| TEST-1 | ProjectTests | Project tests and Player exclusion; Preview-scoped execution | Partial: project tests run via Preview-owned scope; final Player projection and current product journey outstanding. |
| LOG-1 | Diagnostics | Diagnostics owns logs and preserves clear-on-play | Partial: panel-free query and retained active diagnostics tested; reload subscription and journal coverage outstanding. |
| RNG-1 | Math/Runtime | Core stream preserves bit-level sequences and Runtime scope/API | Passed locally: Core Mathematics 25/25; RuntimeRandomTests 2/2 |
| SCENE-1 | Scene | Cold-start discover/open, durable identity and invalid-target refusals | Partial: fresh live target opens after restart and stale target is refused locally; two-platform IPC journey outstanding. |
| SHUT-1 | Product+Backend | Drain, dependency disposal, rollback, cleanup and reopening | Partial: managed cleanup/rollback and BGFX pre-/post-init dependent-device retry through the process lease are covered; native shutdown-failure injection, broader drain order and failing-driver paths remain unverified. |
| DOC-1 | Delivery | Rule, validation, product guidance and evidence reconciliation | Partial: local CLI/MCP guidance and work records are current; the fast validation plan (60 affected owners, 57 required checks) passes architecture and managed compiled API/XML checks. The approved full 60-owner/88-check matrix was not run; broader plan-ID acceptance and external authored Docs content remain separate, and external Docs work does not block engine-local obligations. |

## Evidence prerequisites

The current macOS environment is a VM with an active user console. It can provide development and regression evidence, not the physical no-login Metal acceptance row. Physical Windows Session 0 and Apple Silicon service execution availability remains to be established. Existing hidden-window artifacts are historical and cannot certify B.
