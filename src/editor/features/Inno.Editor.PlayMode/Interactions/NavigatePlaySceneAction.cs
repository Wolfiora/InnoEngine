using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction("play-mode/navigate-scene", description = "Pans and zooms the live Scene camera or frames the current Play selection.")]
internal sealed class NavigatePlaySceneAction(
    EditorPlayModeLoop loop,
    SceneQueries queries,
    IEditorInteractionHost interactions
) : EditorArgumentAction<PlaySceneNavigation>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<PlaySceneNavigation> context)
    {
        PlaySceneNavigation change = context.argument;
        if (change.sessionID != loop.sessionID || change.generation != loop.generation)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The Play session changed.");
        }
        EditorObjectReference? focus = change.frameSelection ? interactions.selection.Capture().primaryReference : null;
        if (change.frameSelection && (focus is null || queries.FindHierarchyTarget(focus.Value) is null))
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Select a current Play object first.");
        }
        return loop.NavigateScene(change.panX, change.panY, change.zoom, change.anchorX, change.anchorY, focus)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "No live Scene camera accepted this gesture.");
    }
}
