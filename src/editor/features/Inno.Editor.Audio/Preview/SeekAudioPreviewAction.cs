using Inno.Editor.Interactions;

namespace Inno.Editor.Audio;

[EditorAction("audio/preview-seek", description = "Seek the current preview voice at a position in seconds.")]
internal sealed class SeekAudioPreviewAction(AudioInspectionModule audio) : EditorArgumentAction<double>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<double> context)
        => audio.Control(context.clientID, preview => preview.Seek(context.argument));
}
