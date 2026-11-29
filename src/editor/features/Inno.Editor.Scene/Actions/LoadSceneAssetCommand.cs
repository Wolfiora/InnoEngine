using System;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_LOAD_SCENE_ASSET,
    priority: 200,
    description = "Loads the target scene asset into the Editor workspace."
)]
internal sealed class LoadSceneAssetCommand(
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
        => string.Equals(context.target.extension, ".iscene", StringComparison.OrdinalIgnoreCase)
           ? workspace.canPersist
             ? EditorActionAvailability.available
             : EditorActionAvailability.Unavailable("Scenes cannot be loaded in this Editor session.")
           : EditorActionAvailability.Unavailable("Only scene assets can be loaded.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<AssetFileEntry> context)
        => string.Equals(context.target.extension, ".iscene", StringComparison.OrdinalIgnoreCase)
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
        => actions.Execute(
            new EditorActionRequest("editor/open", [EditorObjectReference.Capture(context.target)]),
            context.cancellationToken
        );
}
