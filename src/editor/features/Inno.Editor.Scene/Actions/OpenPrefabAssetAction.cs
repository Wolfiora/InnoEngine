using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    "editor/open",
    priority: 200,
    description = "Opens the target prefab asset for editing in the scene workspace."
)]
internal sealed class OpenPrefabAssetAction(
    SceneQueries queries,
    SceneEdits edits
) : EditorAction<PrefabAsset>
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
    protected override EditorActionAvailability Query(EditorActionContext<PrefabAsset> context)
        => queries.FindActiveAuthoringScene() is { } scene
           ? m_outcome.Availability(edits.CheckInstantiatePrefab(scene))
           : EditorActionAvailability.Unavailable("A persistent active scene is required to open a Prefab.");

    /// <summary>
    /// Applies the editor action to the supplied interaction context.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<PrefabAsset> context)
    {
        if (queries.FindActiveAuthoringScene() is not { } scene)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "There is no active editable scene.");
        }
        return m_outcome.Complete(edits.InstantiatePrefabAsync(context.target.identity.persistentID, scene, context.cancellationToken));
    }
}
