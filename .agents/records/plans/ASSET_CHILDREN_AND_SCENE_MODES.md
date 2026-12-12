# Asset children and Scene editing modes

Status: approved; implementation in progress. Baseline: InnoEngine #129, `7128f77a220e204d395cab9ebd33f5e789eb1734`. Deliver on `feat/editor-workbench-refinement` without opening another PR. Verify the delivery commit contains the fetched remote branch tip before every push.

## What exists and what is missing

- The built-in [TextureAssetImporter](../../../src/services/rendering/Inno.Rendering.Assets.Authoring/Importing/TextureAssetImporter.cs#L22-L64) claims PNG and other raster extensions and calls `SetAsset` once for a `TextureAsset`. Keeping that importer is desirable. The [importer registry](../../../src/content/assets/Inno.Assets.Pipeline/Importing/Internal/AssetImporterRegistry.cs#L76-L84) rejects competing registrations for the same extension; replacing the importer would not solve the deeper issue.
- [AssetImportWriter.SetAsset](../../../src/content/assets/Inno.Assets.Pipeline/Importing/Importing/AssetImportWriter.cs#L58-L79) explicitly rejects a second asset. [AssetImportProduct](../../../src/content/assets/Inno.Assets.Pipeline/Importing/AssetImportProduct.cs#L6-L22) carries one managed asset and named byte outputs. [AssetLoader.Catalog](../../../src/content/assets/Inno.Assets.Pipeline/Importing/AssetLoader.Catalog.cs#L94-L144) resolves records by source path or persistent ID; there is no published child record to resolve. An artifact is not an independently typed asset.
- The [File Browser](../../../src/editor/presentation/Inno.Editor.Avalonia/Panels/FileBrowser/AvaloniaFileBrowser.cs#L448-L495) lists real files/folders, and [its drag path](../../../src/editor/presentation/Inno.Editor.Avalonia/Panels/FileBrowser/AvaloniaFileBrowser.AssetDrag.cs#L18-L54) accepts a file entry. [AssetReferenceChoices](../../../src/editor/features/Inno.Editor.Assets/Editing/AssetReferenceChoices.cs#L10-L27) enumerates real files and checks type by path. A disclosure arrow alone cannot produce a resolvable Sprite reference. Both the import/catalog layer and its editor consumers need changes.
- [AvaloniaViewport](../../../src/editor/presentation/Inno.Editor.Avalonia/Viewports/AvaloniaViewport.cs#L81-L106) handles navigation first and queues an unmodified left pick; [frame dispatch](../../../src/editor/presentation/Inno.Editor.Avalonia/Viewports/AvaloniaViewport.cs#L138-L155) forwards it as one pointer call after gizmo hit-testing. [The navigation partial](../../../src/editor/presentation/Inno.Editor.Avalonia/Viewports/AvaloniaViewport.Navigation.cs#L28-L97) owns drag, capture and wheel for built-in navigation. [EditorViewportToolSession](../../../src/editor/framework/Inno.Editor.Interactions/Viewport/EditorViewportToolSession.cs#L61-L110) already routes tool phases and shortcuts, but the stock viewport does not drive that session. An extension must be able to replace navigation and picking, not just add a click callback.

## Generic sub-assets

The source importer retains exactly one primary output. Add a child writer capability to it and allow independently registered contributors to use the same capability after the primary import. These are contract sketches, not final API names.

```csharp
public interface IAssetChildWriter
{
    void Add<TAsset>(
        Guid localID,
        TAsset asset,
        AssetChildPresentation presentation
    ) where TAsset : AssetObject;
}

public abstract class AssetChildContributor<TParent> : AssetChildContributor
    where TParent : AssetObject
{
    protected abstract ValueTask ContributeAsync(
        AssetChildContext context,
        IAssetChildWriter children,
        CancellationToken cancellationToken
    );
}

public readonly record struct AssetChildPresentation(string DisplayName, string? IconID);
```

- Discover contributors by a stable, namespaced registration ID in the existing generation catalog and a supported primary asset type. Context exposes the read-only primary import, typed contributor settings, allowed artifact/source readers and dependency registration. The contributor has no write access to the source, primary object or another contributor's children. Core branches on contracts, never PNG or Sprite. Rendering2D registers for `TextureAsset` and edits its own typed settings through a host Inspector extension; there is no second required authoring file. A model importer can emit meshes or clips through its own writer; a different plugin can contribute to the same source under its own registration.
- Durable key: the existing source asset persistent GUID plus producer ID plus an authored or format-stable local GUID. Mint the globally addressable child GUID deterministically through the engine's identity owner, with an explicit collision check. Persist source GUID, producer and local key in the asset catalog; type comes from the child's Stable Type ID, not display metadata. Continue using existing typed asset references and leases by persistent ID; the source path is a diagnostic/reveal location, never a fallback to the primary asset. File copy allocates a new source GUID; rename, move, label change, reorder and repack leave a child GUID unchanged. Removal produces the existing missing-reference behavior, not a replacement by name or index.
- Publish primary, artifacts and child descriptors atomically at a validated generation boundary. Fail invalid candidates (duplicates, mismatched types or invalid scopes) with producer/source diagnostics; retain the last valid snapshot when candidate import fails. Persist contributor settings via source metadata, with ownership and automatic invalidation on settings, upstream artifact, dependency or contributor changes. Cook only selected, deployable children with their transitive dependencies using the existing runtime asset index; allocate identities before binding to resolve child-to-primary links without reimport recursion. Authoring-only outputs stay out of Player.
- Add read-only catalog enumeration by parent GUID, not pseudo-files in the filesystem index. The Editor builds virtual rows keyed by GUID, lazily expands a source, searches children, opens/reveals the parent or inspects the child, and feeds typed pickers and drag-drop from the same scoped lookup. A child cannot be moved, deleted or renamed as a file; editable labels and membership go through the producer's existing source edit/History path. Revalidate the target and type at drop, save and reload. Icons are neutral IDs with a type-based default; Avalonia resolves visuals.

## Plugin-owned Scene editing modes

Use one UI-neutral per-viewport session host in Editor Interactions. Editor Rendering owns output composition; modes choose the view model, projection and navigation policy. Reuse `EditorViewportToolSession`/gesture context under the new dispatcher rather than keeping two active input stacks. Built-in 3D becomes a regular mode.

```csharp
public interface IEditorSceneMode
{
    IEditorSceneModeSession Open(EditorSceneModeContext context);
}

public interface IEditorSceneModeSession : IDisposable
{
    EditorSceneViewPlan DescribeView(EditorSceneViewSample sample);
    EditorSceneInputResult HandleInput(EditorSceneInput input);
    void Cancel(EditorSceneCancelReason reason);
}

public interface IEditorSceneTool
{
    IEditorSceneToolSession Open(EditorSceneToolContext context);
}

public interface IEditorSceneToolSession : IDisposable
{
    EditorSceneInputResult HandleInput(EditorSceneInput input);
    void Cancel(EditorSceneCancelReason reason);
}
```

- Stable registration metadata supplies mode/tool IDs, labels, icons, ordering and tool applicability. The interaction host resolves each viewport's active scene using the remembered manual choice, the highest positive mode affinity, the project Editor default, then registration order. The `[InnoEditor][SceneModes]` section of `editor.ini` accepts an optional `defaultMode` registration ID and stores explicit choices by viewport and scene identity. The selected mode supplies coordinate mapping and hit-testing, tool routing, navigation and a render/presentation plan. The view plan includes toolbar commands, gizmos and overlays as neutral descriptors. Optional custom chrome belongs to a separate presentation adapter, never to toolkit-neutral mode/session APIs.
- Input includes viewport-local position, pointer ID/device, phase (enter/leave/hover/down/move/up/cancel), changed button and held buttons, wheel delta, key down/up, repeat and modifiers. The mode can consume input, request capture/focus, or decline. The host enforces one capture owner per pointer; moves and terminal events go to that owner even outside bounds. Focus loss, capture loss, Escape, panel close, mode/tool switch, preview generation replacement and plugin reload cancel exactly once and release capture. Cancel precedes disposal. No fallback to an invisible 3D pan/orbit handler.
- View plans can use an orthographic plane, perspective world or page-space stage with zoom/scroll; projection and pick queries remain consistent with the displayed output. A VN mode can select a page or shot and drag actors/text within slide bounds; a 2D mode can offer Rect Tool, pivots, snapping and tile brushes; 3D keeps orbit, fly, world/local gizmos and its own hit-testing. None depends on another mode or a particular Avalonia control.
- All committed edits use the existing Editor actions, scene services and History. A drag is one transaction; Escape/cancellation rolls back the actual edit or discards an uncommitted draft, with no phantom Undo entry. Selection uses the shared Editor selection service and stable references; an editor-only VN page position is view state, not scene mutation. Mode-owned previews are scoped to the viewport/generation via the existing preview service, disposed on mode change/reload and never retained by History. The Avalonia host only translates OS input, executes capture/focus, presents view/overlay/chrome and paints the rendered output.

## Implementation and acceptance after approval

A plugin adds `IEditorSceneModeAffinity` to its existing mode declaration. For example, a VN mode with a `NovelStage` scene component can implement:

```csharp
public int Rate(EditorSceneModeAffinityContext context) => context.Contains<NovelStage>() ? 20 : 0;
```

The query sees only the active scene's components, and the same editor can give a platformer scene a different mode. Runtime `GameSystem` behavior is independent of this editor-only choice. Moving the existing 3D mode to `InnoPlugin.Rendering3D` is deferred.

1. Asset boundary first: implement import products, catalog/identity/serialization/deployment, then use the same list in File Browser, pickers and drag-drop. Prove an importer-owned child and independently contributed child on an unchanged stock texture, stable rename/reimport/move, removal/tombstones, duplicate rejection, scope enforcement, reload and cooked resolution.
2. Scene boundary independently: migrate built-in 3D input through the same dispatcher, test an orthographic tool and a page-space fixture without any Avalonia reference, then verify desktop capture loss, keyboard focus, rollback, multi-viewport isolation, overlays and preview retirement on Metal and Windows. Verify 3D navigation is unchanged.
3. Update scripting API exports, XML, consumers, compiled API boundaries and applicable contract/integration/architecture checks. Rendering2D can adopt the engine APIs after they are accepted; replace the branch's companion-only prototype rather than shipping both paths.
