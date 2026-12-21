using Inno.Audio;
using Inno.Editor.Interactions;

namespace Inno.Editor.Audio;

[EditorQuery("audio/preview-state", description = "Reads the preview voice and supported transport controls.")]
internal sealed class AudioPreviewQuery(AudioInspectionModule audio) : EditorQuery<AudioPreviewState>
{
    /// <inheritdoc/>
    protected override AudioPreviewState Capture(EditorQueryContext context)
    {
        AudioClipPreview? clip = audio.current;
        return new AudioPreviewState(
            clip?.path.ToString(),
            clip?.state ?? AudioPlaybackState.Invalid,
            clip?.metadata.duration.TotalSeconds,
            clip?.canControl == true,
            clip?.playbackBlocker
        );
    }
}
