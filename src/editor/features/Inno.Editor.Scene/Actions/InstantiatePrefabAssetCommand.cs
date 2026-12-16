using System;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.INSTANTIATE_PREFAB_ASSET,
    priority: 200,
    description = "Instantiates the target prefab asset into the active scene."
)]
internal sealed class InstantiatePrefabAssetCommand(
    SceneQueries queries,
    SceneEdits edits,
    IEditorActions actions
) : EditorAction<AssetFileEntry>
{
    private readonly SceneEditActionOutcome m_outcome = new();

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
        => string.Equals(context.target.extension, ".iprefab", StringComparison.OrdinalIgnoreCase)
           ? queries.FindActiveAuthoringScene() is { } scene
             ? m_outcome.Availability(edits.CheckInstantiatePrefab(scene))
             : EditorActionAvailability.Unavailable("An editable active scene is required to instantiate a Prefab.")
           : EditorActionAvailability.Unavailable("Only Prefab assets can be instantiated.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<AssetFileEntry> context)
        => string.Equals(context.target.extension, ".iprefab", StringComparison.OrdinalIgnoreCase)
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
