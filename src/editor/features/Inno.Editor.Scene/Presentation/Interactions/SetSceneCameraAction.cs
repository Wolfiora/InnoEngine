using Inno.Core.Mathematics;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;

namespace Inno.Editor.Scene;

[EditorAction("scene/set-camera", description = "Applies a complete validated navigation snapshot to its scene and viewport.")]
internal sealed class SetSceneCameraAction(SceneQueries queries) : EditorArgumentAction<SceneCamera>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<SceneCamera> context)
    {
        SceneCamera edit = context.argument;
        SceneViewport view = queries.GetViewport(edit.viewportID);
        if (view.sceneID.GetValueOrDefault() != edit.sceneID)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The active scene changed.");
        }
        if (edit.position is not [var x, var y, var z] || edit.rotation is not [var qx, var qy, var qz, var qw]
            || edit.pivot is not [var px, var py, var pz]
        ) {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Supply complete position, rotation and pivot vectors.");
        }
        var state = new EditorViewportNavigationState();
        state.ConfigurePerspective(new Vector3(x, y, z), new Quaternion(qx, qy, qz, qw), edit.fieldOfView, edit.nearClip, edit.farClip);
        state.projection = edit.projection;
        state.mode = edit.mode;
        state.pivot = new Vector3(px, py, pz);
        state.orthographicSize = edit.orthographicSize;
        state.focusDistance = edit.focusDistance;
        state.movementSpeed = edit.movementSpeed;
        view.SetCamera(state);
        return EditorActionResult.Success();
    }
}
