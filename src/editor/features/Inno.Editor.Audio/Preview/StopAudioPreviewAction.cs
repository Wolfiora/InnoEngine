using Inno.Editor.Interactions;

namespace Inno.Editor.Audio;

[EditorAction("audio/preview-stop", description = "Stop the current preview voice.")]
internal sealed class StopAudioPreviewAction(AudioInspectionModule audio) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context) => audio.StopClip(context.clientID);
}
