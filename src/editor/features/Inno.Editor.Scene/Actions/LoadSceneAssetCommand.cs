using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_LOAD_SCENE_ASSET,
    priority: 200,
    description = "Loads the target scene asset into the Editor workspace."
)]
internal sealed class LoadSceneAssetCommand(
    AssetPipeline assets,
    IEditorSceneWorkspace workspace,
    IEditorActions actions
) : EditorAction<AssetFileEntry>
{
    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry> context)
    {
        string? failure = CurrentSceneAssetFailure(context.target);
        return failure is null
               ? workspace.canPersist
                 ? EditorActionAvailability.available
                 : EditorActionAvailability.Unavailable("Scenes cannot be loaded in this Editor session.")
               : EditorActionAvailability.Unavailable(failure);
    }

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<AssetFileEntry> context)
        => CurrentSceneAssetFailure(context.target) is null
           ? EditorActionPresentation.visible
           : EditorActionPresentation.hidden;

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The delegated operation outcome.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        string? failure = CurrentSceneAssetFailure(context.target);
        return failure is null
               ? actions.Execute(
                   new EditorActionRequest("editor/open", [EditorObjectReference.Capture(context.target)]),
                   context.cancellationToken
               )
               : EditorActionResult.Failure(EditorActionStatus.Failed, failure);
    }

    private string? CurrentSceneAssetFailure(AssetFileEntry target)
    {
        if (!assets.TryGetFileSystemEntry(target.assetPath, out AssetFileEntry current))
        {
            return "The scene asset was deleted or removed from the current source mount.";
        }
        if (current.identity.runtimeIdentity != target.identity.runtimeIdentity)
        {
            return "The scene asset identity changed after discovery.";
        }
        if (!assets.TryGetInfo(target.assetPath, out AssetInfo? info)
            || info is not { sourceKind: AssetSourceKind.File }
        ) {
            return "The scene asset has not yet been indexed in the current catalog.";
        }
        if (info.persistentID == Guid.Empty
            || !info.assetPath.Equals(target.assetPath)
            || !string.Equals(current.extension, ".iscene", StringComparison.OrdinalIgnoreCase)
            || !assets.TryGetAssetType(info.assetPath, out Type? type)
            || type != typeof(SceneAsset)
        ) {
            return "Only current scene assets can be loaded.";
        }
        return null;
    }
}
