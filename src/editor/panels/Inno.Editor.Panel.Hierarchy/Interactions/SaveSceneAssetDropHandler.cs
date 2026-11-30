using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorDrop(HierarchyInteractionIDs.C_FILE_BROWSER_AREA)]
internal sealed class SaveSceneAssetDropHandler : EditorDrop<GameScene, string>
{
    private readonly AssetPipeline m_assets;

    internal SaveSceneAssetDropHandler(AssetPipeline assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        m_assets = assets;
    }

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor drop status that represents the completed operation.
    /// </returns>
    protected override EditorDropStatus Query(EditorDropContext<GameScene, string> context)
        => context.interactions.Query(CreateRequest(context)).canExecute ? EditorDropStatus.Accept() : EditorDropStatus.rejected;

    /// <summary>
    /// Validates and applies the current editor drag-and-drop interaction atomically.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor drop result that represents the completed operation.
    /// </returns>
    protected override EditorDropResult Drop(EditorDropContext<GameScene, string> context)
    {
        EditorActionResult result = context.interactions.Execute(CreateRequest(context));
        if (!result.succeeded
            || !result.values.TryGetValue(SceneActionIDs.C_PATH_VALUE, out string? path)
            || !m_assets.TryGetFileSystemEntry(AssetPath.Parse(path), out AssetFileEntry selection)
        ) {
            return EditorDropResult.rejected;
        }
        _ = context.interactions.For(context.area, selection).Select();
        return EditorDropResult.Accepted(selection);
    }

    private static EditorActionRequest CreateRequest(EditorDropContext<GameScene, string> context)
        => context.interactions.CreateRequest(
            SceneActionIDs.C_SAVE_SCENE_TO_DIRECTORY,
            context.target,
            [EditorObjectReference.Capture(context.source)]
        );
}
