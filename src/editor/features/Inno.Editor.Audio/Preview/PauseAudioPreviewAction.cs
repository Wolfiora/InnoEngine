using Inno.Editor.Interactions;

namespace Inno.Editor.Audio;

[EditorAction("audio/preview-pause", description = "Pause the current preview voice.")]
internal sealed class PauseAudioPreviewAction(AudioInspectionModule audio) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => audio.Control(context.clientID, static preview => preview.Pause());
}
