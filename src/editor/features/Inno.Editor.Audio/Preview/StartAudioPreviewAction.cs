using Inno.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Audio;

[EditorAction("audio/preview-start", description = "Auditions the imported clip at an asset path.")]
internal sealed class StartAudioPreviewAction(AudioInspectionModule audio) : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => audio.Start(context.clientID, AssetPath.Parse(context.argument), false);
}
