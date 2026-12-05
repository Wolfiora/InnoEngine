using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.C_EXIT,
    description = "Discards the Play world and its temporary History and restores Edit Mode; edits made while playing are not saved."
)]
internal sealed class ExitPlayModeAction(IEditorPlayMode playMode) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => playMode.state is EditorPlayModeState.Compiling
           or EditorPlayModeState.Preparing
           or EditorPlayModeState.Playing
           or EditorPlayModeState.Failed
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Play Mode is not active.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => playMode.ExitPlayMode()
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(
               EditorActionStatus.Unavailable,
               "The Play Mode request was rejected in state " + playMode.state + "."
           );
}
