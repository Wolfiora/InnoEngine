using Inno.Editor.Interactions;

namespace Inno.Editor.Audio;

[EditorAction("audio/preview-resume", description = "Resume the current preview voice.")]
internal sealed class ResumeAudioPreviewAction(AudioInspectionModule audio) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => audio.Control(context.clientID, static preview => preview.Resume());
}
