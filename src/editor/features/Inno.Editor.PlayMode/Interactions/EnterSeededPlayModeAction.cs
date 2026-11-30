using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.C_ENTER,
    description = "Compiles scripts and enters Play Mode with an isolated copy of the open scenes and an explicit random seed; "
                  + "poll play-mode/state until Playing."
)]
internal sealed class EnterSeededPlayModeAction(EditorPlayModeModule playMode) : EditorArgumentAction<EditorPlayModeEnter>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<EditorPlayModeEnter> context)
        => playMode.state is EditorPlayModeState.Editing or EditorPlayModeState.Failed
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Play Mode is already " + playMode.state + ".");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<EditorPlayModeEnter> context)
        => playMode.EnterPlayMode(context.argument.randomSeed)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(
               EditorActionStatus.Unavailable,
               "The Play Mode request was rejected in state " + playMode.state + "."
           );
}
