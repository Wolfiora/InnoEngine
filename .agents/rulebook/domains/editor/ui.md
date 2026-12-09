---
paths: ["src/editor/presentation/**"]
tags: [editor-layout, editor-acceptance, editor-standard]
---
# Editor UI

## 24. Editor forms and scrolling

- Each visible region has one scrolling owner. Parent Panel/Modal, layout Child and content Child must not produce scrollbars in the same direction for the same content. A parent hosting a fill-area scrollable Child disables the corresponding scrolling.
- Editor forms share label and input columns. Allocate their available width in a 2:3 ratio after deducting any action column. Labels wrap and row height follows content.
- Verify actual overflow and responsive layout at small window sizes, with long text and at different zoom levels.
- Shared Editor dropdowns constrain popups to the available screen space.
- Floating windows, popups and modals must block underlying panel actions and canvas gestures. The presentation layer filters Play input according to the Game View focus policy. Platform events use Inno.Core.Events.
- Tree disclosure controls, text and overlay buttons each own an independent hit region. Verify same-frame move and press, text double-click, disclosure expansion and overlay buttons. The expanded disclosure tip and connector use the same drawing origin.

## 32. Editor UI ownership and acceptance

- Domain editing in features remains independent of Avalonia and Dock. The presentation assembly composes their APIs. Generic Graph mechanisms remain independent of Shader semantics.
- Each workbench owns its dock layout and floating windows. Docking transfers each panel view to its new host, and shutdown detaches views before retiring their owners.
- Continuous Inspector and viewport edits use one `EditorEditGesture` over a client-owned shared action operation. Each sample submits a transactional action immediately; Escape, client disposal and generation retirement roll back unfinished work before releasing domain owners. Explicit Save and unrelated presentation commands finish the current gesture before their own operation. Preparation inside an owned update or rollback must not reenter presentation and prematurely commit that operation. No feature may delay History publication behind a separate UI-active flag.
- Selection, deferred commands and cross-frame tools resolve identities through Core Identity. Batch operations validate the complete selection, normalize overlapping roots and roll back atomically. Mixed, Missing, read-only and unassigned states remain distinct.
- Final delivery must evaluate architecture, organization, state/lifetime cleanliness, abstraction, reuse, visual consistency, extensibility, interaction, Undo/Redo, menu clarity and component granularity individually. Each evaluation must identify actual evidence, limitations and remaining improvements; directory changes and interface counts alone are insufficient.
- Reassess completion against the original approved plan, including every functional and quantitative acceptance requirement. Separate missing implementation from missing evidence; green CI and focused benchmarks cannot establish untested scale, visual, reload or lifecycle guarantees. Correct stale completion statements and issue ledgers when later review finds a gap.
- UI-neutral name formatting and Action/Menu queries must work without a native context or drawing session. Keep pure label formatting in Editor Core; only drawing and native borrows require an active UI scope.
- Temporary presentation worlds register their borrowed Core allocator through the existing selection coordinator's routing lease. Restore Edit selection before releasing that lease; failed retirement must preserve its owner. The routing table never becomes a second live-object authority.
- Boxed value types are not automatically neutral: a host struct may contain extension objects. Cross-callback targets retain only known neutral scalars strongly; all other non-identity objects use weak references, including boxed structs. Selection, focus and snapshots must not prolong their referenced objects' lifetime.
- The formal script SDK host references the actual exported API owners directly, including reusable presentation libraries when required. It must not use concrete Panels as transitive dependency carriers for asset, shader or graph authoring APIs.

- Content-sized modals prepare one coherent frame snapshot and measure it before opening. Explicitly sized resizable windows prepare after current native input establishes their content bounds. Never invoke arbitrary drawing callbacks twice for measurement or rely on the previous message height.
- Shared dialog widgets own text wrapping, progress, bounded body scrolling and action spacing. Domain callers consume those controls and shared metrics; they must not compensate with empty lines, arbitrary padding or a second scroll owner. Escape action behavior is explicit.
- Workflow progress and cancellation are bound to the original owner and operation identity. Late callbacks cannot overwrite a newer request or a cancellation state, and progress presentation cannot weaken publication or generation retirement.

- CI and local acceptance must follow the actual changed owners. Use scoped Editor verification for bounded UI changes; retain full verification for build, platform, backend, SDK, shared runtime or unknown owners. Record omitted checks explicitly and never bypass production validation to shorten CI.

## Delivery and acceptance

Changes update source, callers, project references, public XML, documentation and applicable tests together. Use real public contracts and replaceable boundaries, without IVT, private reflection or test backdoors.

The Build entry's unified validate plan orchestrates existing xUnit/VSTest and real product journeys, recording domain, public-contract, integration, Native and product evidence separately. Select contract, workflow, visual and lifecycle assertions through actual dependencies, without rebuilding the same project for multiple profiles. Retain SDK, source identity, TRX and summaries for each execution. Empty discovery or zero isolated-process execution is not success. Product acceptance uses the actual platform-declared renderer and startup expectations; shared entries do not embed backend names as default assertions. Stable --artifacts-path and independent --output select the build owner and run logs respectively. Isolated entries may explicitly select a shorter temporary root with -TemporaryDirectory; otherwise retain OS TEMP/TMP rather than nesting it implicitly in deep result paths. Ordinary and isolated processes use the same temporary owner.

One Settings Apply reuses one History transaction and accepts a new baseline only after every dirty owner succeeds. On failure, attempt rollback first and retain drafts. Show recoverable file/validation failures in the window with complete diagnostics. Lost History integrity prevents further Apply; do not swallow errors and retry. Open settings windows borrow the current generation's editable objects and use the existing admission guard to defer reload, restoring admission on close. Do not create another restoration or History system.

Acceptance orchestration obtains actual Native target, tool target and product properties from the official Editor entry, without globally overriding InnoTestNativeProduct. Tests requiring native deployment declare their own products/targets. Pure contract tests do not automatically prepare a complete product merely because their transitive references include a Native assembly. Ordinary execution, isolated discovery and isolated execution use the same SDK inputs.



Final reports separately assess architecture, organization, state/lifetimes, abstraction, reuse, style, extensibility, interaction, Undo/Redo, menus and granularity, with evidence and limitations for each. Neat directories, test counts or successful startup do not replace visual/input acceptance, repeated reload, resource convergence and paired performance measurements.

## Dynamic Modal state and size

- Window size, wrapping and drawing use one snapshot for the current frame, never the previous message's height.
- Preparation only reads and measures. The original domain owner verifies the operation before executing actions. Do not invoke drawing callbacks twice for measurement.
- Unified metrics express padding, item spacing, button height and font scale. Business Modals do not compensate with extra blank lines, fixed oversized heights or scattered numbers.
- Messages and details share one body scrolling owner, with actions remaining reachable. Children do not duplicate outer padding already supplied by the parent window.
- Distinguish declared, content-sized and user-resized dimensions. Partially specified dimensions must also be interpreted correctly.
- Regressions cover same-frame content growth/shrinkage, empty text, changed actions and fractional scale.

### Select CI acceptance by responsibility

Engine CI selects checks from the complete Git change set and actual SDK dependencies, not issue numbers or temporary omission of failures to save time. Isolate Editor domain, presentation, workflow and lifecycle tests by execution prerequisites. Selected products retain actual native smoke and product journeys. Release, NativeAOT restore, Player Support Packs and complete functional matrices belong to explicit full acceptance. Build, Native and reload changes select the corresponding deep checks when affected. Unknown owners or uninferable shared inputs produce visible diagnostics and conservative expansion. Manual dispatch supports full acceptance. Engine CI has no time-based triggers.

Inno.Tooling.Validation is the sole plan owner and does not weaken production-build integrity. Moves cover old and new owners; PRs use actual merge candidates and merge bases; local plans include staged, unstaged and untracked files. Record selection reasons and exclusions. A bounded pass is not a complete product/device matrix pass. Unavailable required environments, missing results and empty required tests fail or block.

Cheap architecture rules remain repository-wide. Prepare compilation metadata and documentation examples from actual dependencies, sharing the batch graph across architecture, tests and documentation. Impact analysis includes project references, imports, source, resources and generated inputs. Text similarity cannot declare SDK/TFM/shared-build changes irrelevant. Log directories, reports, commits/pushes and session recovery do not justify repeated acceptance. Reuse only deterministic evidence with matching inputs, tools, environments and artifacts.
