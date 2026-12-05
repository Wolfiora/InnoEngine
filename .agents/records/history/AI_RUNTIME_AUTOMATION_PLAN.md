# AI runtime automation plan (final)

Historical implementation sequence from `feat/extend-plugin-contracts` (PR #123). Use the [retained Editor automation plan](../plans/EDITOR_AUTOMATION.md) for current scope, ownership and acceptance; this record's standalone product-mode requirements no longer apply.

## 0. Principles

- Reuse first. Every phase starts by re-reading the owning source; anything already implemented stays as is.
- One implementation for GUI, attached CLI, windowless CLI and MCP; no game-specific actions.
- No change under `backends/`, no native rebuild, no parallel managers, no implicit fallbacks.
- Commits use `type(scope): description`; author and committer are the user.
- `rules select --paths <phase files>` before each phase; `--tags new-boundary` for Phase 8.
- InnoEngine.Docs is untouched; InnoEngine.Samples changes only in Phase 10.

## 1. Source audit: kept as is

| Capability | Already implemented | Source | Plan |
|---|---|---|---|
| Play isolation | Snapshot → separate Play `RuntimeSession` and identity domain; selection follows it | `EditorSceneWorkspace.PlayMode.cs` | keep |
| Play edits | Allowed (`CanEdit`), isolated History branch (`BeginHistoryIsolation`), `IsDirty` false, save blocked (`canPersist`), discarded on exit | `EditorPlayModeController.cs`, `EditorSceneWorkspace.cs` | keep |
| Play-world queries | `m_workspace.scenes` returns the Play world while playing, so `scene/*` already reads Play | `EditorSceneWorkspace.cs:114` | keep; only previews are missing |
| Preview worlds | Own session and domain, pause, resume, single-frame step at `fixedDeltaTime`, render, capture | `EditorPreviewModule.cs` | extend `step` only |
| Per-preview input | Each preview owns an `IInputEventSource`; events reach it through `source.ProcessEvent` | Desktop `EditorHost.cs` preview options | reuse as the injection point |
| Plugin devices | `Input.ConnectDevice(typeID)`, `Gamepad.C_TYPE_ID` | `Inno.Input/Input.cs` | reuse for gamepads |
| Core input events | `KeyPressedEvent`, `KeyReleasedEvent`, `MouseMovedEvent`, `MouseButton*Event`, `MouseScrolledEvent`, `TextInputEvent`, `GamepadEvent` | `Inno.Core.Events/Events` | reuse; no new event types |
| Clock | Fixed steps, pause, time scale, frame count in `RuntimeClock`; `RuntimeSession.Tick` | `Inno.Runtime` | reuse |
| Argument contracts | `describe` returns `targetContract`, `argumentContract`, `parameterContracts` (kind, members, names) | `EditorActionDescriptor.cs`, `EditorActionValueContract.cs` | keep; no JSON Schema layer |
| Property contracts | `ScenePropertySnapshot.contracts`, `inspection` (`isVisible`, `isReadOnly`, range) | `ScenePropertySnapshot.cs` | keep fields |
| Console data | Occurrences already hold `stackTrace`, `sessionID`, file, line, level, source | `EditorConsoleOccurrence.cs` | reuse; only a query is missing |
| Batch, transactions, operations | `batch`, `begin/commit/cancel`, `operation` | automation protocol | reuse |
| Prefab instantiate | `scene/instantiate-prefab-asset` | `InstantiatePrefabAssetCommand.cs` | keep |

Audit result for missing pieces: no Play actions besides `play-mode/toggle`; Play Mode is absent from the
windowless host because `EditorPlayModeModule` needs `EditorPlayModeLoop` and `IEditorAudioHost`, which
only the desktop host provides; no log query; no event cursor; no test scope or runner; no random API;
no duplicate, copy-values or multi-property action; `scene/properties` filters hidden properties;
mismatch refusals carry no expected contract; rendering exists only in the desktop host.

## 2. Commit sequence

| # | Subject |
|---|---|
| 1 | `docs(records): add AI runtime automation plan` |
| 2 | `feat(interactions): report expected contracts on declaration mismatch` |
| 3 | `feat(scene): list hidden serialized properties` |
| 4 | `feat(scene): resolve scene queries in preview worlds` |
| 5 | `feat(hosting): compose play mode in the windowless host` |
| 6 | `feat(playmode): add play mode enter, exit, pause and step actions` |
| 7 | `feat(playmode): inject input into runtime worlds` |
| 8 | `feat(runtime): add session-seeded random` |
| 9 | `feat(playmode): step frames and run until a condition` |
| 10 | `refactor(hosting): move preview rendering into shared hosting` |
| 11 | `feat(hosting): create a windowless render device` |
| 12 | `feat(diagnostics): add editor log query` |
| 13 | `feat(automation): add event journal and events operation` |
| 14 | `feat(scripting): add tests script scope` |
| 15 | `feat(testing): add project test runner` |
| 16 | `feat(scene): add duplicate, copy values and multi-property actions` |
| 17 | `docs(skills): document runtime automation in the editor CLI skill` |
| 18 | `docs(records): record runtime automation acceptance` |

Each commit builds and passes its focused tests. Later fixes are new commits.

## Phase 1: refusals and hidden properties (commits 2-3)

```text
src/editor/framework/Inno.Editor.Interactions/Actions/
├─ EditorActionRouter.Requests.cs    MOD  mismatch message lists each declaration of the action:
│                                         "Expected target GameObject (area scene, argument none); received GameScene."
└─ EditorActionResult.cs             MOD  + IReadOnlyList<EditorActionDescriptor> candidates (existing descriptor type)
src/editor/automation/Inno.Editor.Automation/Protocol/EditorAutomationResponse.cs  MOD  + candidates
src/editor/features/Inno.Editor.Scene/Queries/
├─ SceneQueries.Properties.cs        MOD  removes `.Where(item => item.inspection.isVisible)`; canRead filter stays
└─ ScenePropertySnapshot.cs          MOD  + IReadOnlyList<string> dependsOn (members read by inspector conditions)
src/editor/framework/Inno.Editor.Inspection/Metadata/InspectorConditionEvaluator.cs
                                     MOD  internal helper returning the member names a condition reads
```
GUI Inspector keeps hiding invisible fields; only the query returns them.
Tests: `Inno.Editor.Interactions.Tests/Actions/DeclarationMismatchTests.cs`,
`Inno.Editor.Features.Tests/Scene/HiddenPropertyQueryTests.cs` (sprite `sampling`, `lightBlendStyles`,
assignment and Undo of a hidden field).

## Phase 2: preview worlds in scene queries (commit 4)

```text
src/editor/features/Inno.Editor.Scene/
├─ Worlds/IEditorRuntimeWorlds.cs    NEW  public: Register(RuntimeSession) → IDisposable; Contains(GameScene)
├─ Worlds/EditorRuntimeWorlds.cs     NEW  internal; holds registered preview sessions only
├─ Queries/SceneQueries.cs           MOD  Resolve accepts m_workspace.scenes or a registered preview world
└─ Documents/SceneEdits.cs           MOD  preview targets: direct serialization write, no History, never dirty
src/editor/features/Inno.Editor.PlayMode/Previews/EditorPreviewModule.cs
                                     MOD  after RegisterIdentityDomain also registers the session with IEditorRuntimeWorlds
```
Identity resolution stays in `EditorInteractions.TryResolveIdentity`; no second resolver. Save actions
already refuse non-persistable scenes; preview targets get the explicit reason
"Preview worlds cannot be saved." Tests: query, edit, stale reference after `preview/stop`, two previews isolated.

## Phase 3: Play Mode in every host (commits 5-6)

```text
src/editor/hosting/Inno.Editor.Hosting/
├─ EditorHost.cs                     MOD  adds EditorPlayModeLoop, Play RuntimeSessionOptions and an audio host to services
├─ EditorHostOptions.cs              MOD  + createPlaySubsystems, audio host factory
└─ Automation/EditorCliApplication.cs MOD  pumps EditorHost.Update at 60 Hz while Play runs unpaused
src/editor/features/Inno.Editor.PlayMode/
├─ Interactions/PlayModeInteractionIDs.cs  MOD  + C_ENTER, C_EXIT, C_PAUSE, C_RESUME, C_STEP
├─ Interactions/EnterPlayModeAction.cs     NEW  play-mode/enter (optional randomSeed)
├─ Interactions/ExitPlayModeAction.cs      NEW  play-mode/exit
├─ Interactions/PausePlayModeAction.cs     NEW  play-mode/pause, play-mode/resume via RuntimeSession.isPaused
├─ Interactions/StepPlayModeAction.cs      NEW  play-mode/step {frames}
├─ Interactions/PlayModeStateQuery.cs      NEW  play-mode/state: state, failure, paused, frameCount, randomSeed, scene refs
└─ Runtime/EditorPlayModeController.cs     MOD  Pause, Resume, Step(frames, delta)
```
`play-mode/toggle` and the toolbar stay unchanged. Verify first: the windowless audio choice (selected audio
adapter without output, or an existing disabled device option). If no silent device exists, stop and ask.
Tests: `PlayModeActionsTests.cs` (Features.Tests), `PlayModeJourneyTests.cs` (Automation.Integration.Tests).

## Phase 4: virtual input (commit 7)

```text
src/editor/features/Inno.Editor.PlayMode/Input/
├─ RuntimeInputIDs.cs                NEW
├─ RuntimeInputArguments.cs          NEW  kind (key-down, key-up, pointer-move, pointer-down, pointer-up, scroll, text,
│                                         gamepad-connect, gamepad-value, gamepad-disconnect), key, button, x, y, text, slot, control, value
├─ RuntimeInputAction.cs             NEW  runtime/input; target = Play or preview scene reference
└─ RuntimeInputRouter.cs             NEW  internal; maps arguments to existing Core events and queues them
src/editor/features/Inno.Editor.PlayMode/Previews/EditorPreviewModule.cs   MOD  keeps each preview's IInputEventSource
src/editor/features/Inno.Editor.PlayMode/Runtime/EditorPlayModeController.cs MOD  exposes the Play input source internally
```
Queued events are delivered with `IInputEventSource.ProcessEvent` immediately before the next tick, so
GUI input and automation input take the same path into `InputRuntime`. Tests: key held across steps,
release, pointer, text, gamepad, wrong world, retired world.

## Phase 5: random and deterministic stepping (commits 8-9)

Random is one static API, `Random`, beside `Time` in `Inno.Runtime`. No Mathematics type.

```text
src/runtime/engine/Inno.Runtime/
├─ Execution/RuntimeRandom.cs        NEW  internal; xoshiro128** state seeded by SplitMix64; bound by ExecutionSlot like RuntimeClock
├─ Execution/Random.cs               NEW  public static: seed, value, Range(int,int), Range(float,float), insideUnitCircle, onUnitCircle
├─ Hosting/RuntimeSessionOptions.cs  MOD  + int? randomSeed (null → OS entropy)
├─ Hosting/RuntimeSession.cs         MOD  owns RuntimeRandom; + randomSeed; EnterExecutionScope binds it next to m_clock
└─ Properties/ScriptingApi.cs        MOD  [assembly: ScriptingApiExport(typeof(Random), ScriptingApiScope.Runtime)]
src/editor/features/Inno.Editor.PlayMode/
├─ Previews/EditorPreviewStart.cs    MOD  + randomSeed, frameDelta (default = session fixedDeltaTime)
├─ Previews/EditorPreviewStep.cs     NEW  frames (1..10000)
├─ Previews/StepPreviewAction.cs     MOD  EditorAction<GameScene, EditorPreviewStep>; no argument keeps one frame
├─ Runtime/RunUntilArguments.cs      NEW  target property, comparison (equals|notEquals|greater|less), json value, maxFrames, timeoutMilliseconds
├─ Runtime/RunUntilAction.cs         NEW  runtime/run-until on a paused Play or preview world
└─ Runtime/RunUntilResult.cs         NEW  frames, reason ConditionMet|FrameLimit|Timeout|Exception|Cancelled
```
Rules: one stream per session; never persisted; the facade is thread-affine to the session thread and throws on
job workers; the effective seed is reported by `play-mode/state` and `play/previews`; integer arithmetic gives
identical sequences on every platform. Tests: known-answer vectors, range bounds, session isolation, worker refusal,
600-frame replay equality.

## Phase 6: windowless rendering (commits 10-11)

`EditorRenderingHostService` uses `IPresentationContext` in 11 places, only to register and draw textures.

```text
src/editor/hosting/Inno.Editor.Hosting/Rendering/
├─ EditorRenderingHostService.cs     MOVE from Desktop; presentation becomes IEditorPreviewPresenter?
├─ IEditorPreviewPresenter.cs        NEW  internal: Register, Unregister, DrawViewport, DrawImage
├─ EditorViewportCapture.cs          MOVE from Desktop
└─ EditorViewportCapturePipeline.cs  MOVE from Desktop
src/editor/hosting/Inno.Editor.Hosting.Desktop/Hosting/
├─ EditorPresentationPreviewPresenter.cs NEW  adapts IPresentationContext
└─ EditorHost.cs                     MOD  passes the presenter
src/editor/hosting/Inno.Editor.Hosting/
├─ EditorHost.cs                     MOD  Offscreen: CreateDevice(window = null) → RenderRuntime → service without presenter
├─ EditorHostOptions.cs              MOD  + EditorHostRendering rendering (None | Offscreen)
└─ Automation/EditorCliOptions.cs    MOD  --rendering offscreen|none, default offscreen
```
Without a presenter, `Draw` reports "This host does not present Editor UI." Device failure exits with the
adapter diagnostic; `--rendering none` must be chosen explicitly. Verify first: shared hosting may reference
`Inno.Rendering.Runtime` and the rendering adapter catalog. Tests: `Inno.Editor.Hosting.Tests/Rendering/*`,
`Inno.Editor.PlayMode.Native.Tests/WindowlessPreviewCaptureTests.cs` on macOS Metal and Windows D3D.

## Phase 7: logs and events (commits 12-13)

```text
src/editor/framework/Inno.Editor.Diagnostics/EditorLogsQuery.cs   NEW  editor/logs over EditorConsole.Capture():
                                                                       level, source, sessionID, text, offset, count
                                                                       (Verify: project may reference Interactions; else Hosting owns it)
src/editor/framework/Inno.Editor.Interactions/Events/
├─ EditorEventRecord.cs              NEW  cursor, kind, utcTime, sessionID, payload JSON
├─ EditorEventKinds.cs               NEW  log, action, operation, compilation, play-mode, preview
├─ IEditorEvents.cs                  NEW  Read(after, kinds, count) → records, nextCursor, gap
└─ EditorEventJournal.cs             NEW  bounded ring (4096) fed by existing Core Events and ILogSink
src/editor/automation/Inno.Editor.Automation/Protocol/
├─ EditorAutomationProtocol.cs       MOD  + "events"
├─ EditorAutomationRequest.cs        MOD  + after, kinds, waitMilliseconds (0..30000)
├─ EditorAutomationResponse.cs       MOD  + events, nextCursor, gap
└─ EditorAutomationDispatcher.cs     MOD
src/editor/automation/Inno.Editor.Automation/Transport/EditorAutomationServer.Connection.cs  MOD  wait off the Editor thread
src/editor/hosting/Inno.Editor.Hosting/Automation/EditorCliApplication.Mcp.cs               MOD  + events tool (11)
```
Tests: cursor order, gap, filters, wait wake-up, runtime exception with stack in `editor/logs`, MCP tool list.

## Phase 8: project tests (commits 14-15)

```text
src/runtime/scripting/Inno.Scripting.Compiler/
├─ Assets/ScriptAssemblyScope.cs     MOD  + Tests
├─ Importers/CSharpScriptImporter.cs MOD  *.test.cs → Tests
├─ Importers/ScriptAssemblyDefinitionImporter.cs MOD
├─ Compilation/ScriptSourceSet.cs    MOD  Inno.TestScripts; Tests may reference Runtime and Editor, never the reverse
├─ Compilation/ScriptCompilerEngine.cs MOD Tests uses the Editor API set plus the testing API
├─ Compilation/ScriptProjectGenerator.cs MOD Inno.TestScripts.csproj in InnoProject.sln
├─ Compilation/ScriptIdePluginReferenceBuilder.cs MOD
└─ Compilation/ScriptDeploymentContractValidator.cs MOD Player deployment refuses Tests assemblies
src/foundation/extensibility/Inno.Extensibility.Modules/Metadata/AssemblyScope.cs, ModuleHost.cs  MOD  Tests loads only in Editor products
src/editor/features/Inno.Editor.Testing/      NEW project
├─ Properties/ScriptingApi.cs
├─ PlayTestAttribute.cs              scene, randomSeed, maxFrames
├─ EditorTestAttribute.cs
├─ PlayTestContext.cs                Find<T>, FindAll<T>, Press, Release, Tap, PointerMove/Down/Up, Gamepad,
│                                    Frames(n), RunUntil(Func<bool>, maxFrames), Capture(name), logs
├─ EditorTestContext.cs              Execute, Query, LoadScene, LoadPrefab
├─ TestAssert.cs, TestAssertionException.cs
├─ Runner/ProjectTestCatalog.cs, ProjectTestRunner.cs, ProjectTestFramePump.cs
├─ Runner/ProjectTestResult.cs, ProjectTestOutcome.cs, ProjectTestRunStore.cs (Library/Editor/Tests via Core IO)
└─ Interactions/RunTestsAction.cs (test/run), TestListQuery.cs (test/list), TestResultsQuery.cs (test/results)
tools/Inno.Tooling.Architecture      MOD  reference group for Inno.Editor.Testing
```
Each `[PlayTest]` runs in its own paused preview driven by Phases 4-5. Tests: scope and reference direction,
IDE project, catalog, pass/fail/exception/timeout/cancel, plugin tests, Player excludes Inno.TestScripts.

## Phase 9: composite authoring (commit 16)

```text
src/editor/features/Inno.Editor.Scene/Actions/
├─ DuplicateGameObjectAction.cs      NEW  scene/duplicate-game-object; reuses subtree serialization and SceneSubtreeHistory
├─ CopyComponentValuesAction.cs      NEW  scene/copy-component-values; same component type; one History entry
├─ SetScenePropertiesAction.cs       NEW  scene/set-properties; ScenePropertyAssignment[]; one History entry
└─ SceneActionIDs.cs                 MOD
```
Tests: references inside duplicates remapped, Undo/Redo, cross-type refusal, partial failure leaves no change.

## Phase 10: integration (commits 17-18)

- `.agents/skills/inno-editor-cli/SKILL.md`: worlds, input, stepping, logs, events, tests.
- Public XML for every new public member; API projection checked.
- Samples FlappyBird: `Random.Range` replaces `System.Random`; `Assets/FlappyBird/Tests/FlappyBirdPlay.test.cs`.
- Acceptance record under `.agents/records/acceptance/`.

## Validation and acceptance

1. Focused build and tests per commit; unified validation through `inno-verify` at the end.
2. macOS locally and Windows through the child session: native tests and windowless PNG capture.
3. Windowless CLI, MCP and attached CLI each run:
   `preview/start {randomSeed:1}` → `runtime/input` Space → `preview/step {frames:60}` → `scene/properties`
   → `preview/capture` → `editor/logs` → `events` → `preview/stop` → `play-mode/enter` → `play-mode/exit`
   → `test/run` → `test/results` all Passed.
4. CI on PR #123 complete; skipped or pending checks reported as such.

## Out of scope

Touch and XR devices, networked multi-world sessions, Editor UI capture, Editor UI library replacement, Docs pages.
