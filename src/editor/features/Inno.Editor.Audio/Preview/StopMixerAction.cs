using Inno.Editor.Interactions;

namespace Inno.Editor.Audio;

[EditorAction("audio/stop-mixer", description = "Releases the current mixer audition.")]
internal sealed class StopMixerAction(AudioInspectionModule audio) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context) => audio.StopMixer(context.clientID);
}
