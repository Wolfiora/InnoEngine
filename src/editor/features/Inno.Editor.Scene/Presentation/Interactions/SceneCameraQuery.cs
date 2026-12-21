using Inno.Editor.Interactions;
using Inno.Editor.Rendering;

namespace Inno.Editor.Scene;

[EditorQuery("scene/camera", description = "Reads the current navigation state by scene viewport ID.")]
internal sealed class SceneCameraQuery(SceneQueries queries) : EditorQuery<string, SceneCamera>
{
    /// <inheritdoc/>
    protected override SceneCamera Capture(EditorQueryContext<string> context)
    {
        SceneViewport view = queries.GetViewport(context.argument);
        EditorViewportNavigationState state = view.camera;
        return new SceneCamera
        {
            viewportID = context.argument,
            sceneID = view.sceneID.GetValueOrDefault(),
            projection = state.projection,
            mode = state.mode,
            position = [state.position.x, state.position.y, state.position.z],
            rotation = [state.rotation.x, state.rotation.y, state.rotation.z, state.rotation.w],
            pivot = [state.pivot.x, state.pivot.y, state.pivot.z],
            orthographicSize = state.orthographicSize,
            fieldOfView = state.fieldOfView,
            nearClip = state.nearClip,
            farClip = state.farClip,
            focusDistance = state.focusDistance,
            movementSpeed = state.movementSpeed
        };
    }
}
