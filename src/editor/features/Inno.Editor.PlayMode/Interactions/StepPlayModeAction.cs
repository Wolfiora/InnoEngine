using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(PlayModeInteractionIDs.STEP, description = "Simulates one fixed-delta frame of a paused Play session.")]
[EditorToolbarItem(
    PlayModeInteractionIDs.STEP,
    PlayModeInteractionIDs.WORKSPACE_TOOLBAR_AREA,
    EditorToolbarIcon.Step,
    "Step one frame",
    order: -100
)]
internal sealed class StepPlayModeAction(IEditorPlayMode playMode) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => playMode.isPaused
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Pause Play Mode before stepping frames.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => playMode.Step(1)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(
               EditorActionStatus.Unavailable,
               "The Play Mode request was rejected in state " + playMode.state + "."
           );
}
