using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    "play/previews",
    description = "Lists isolated scene preview sessions with their source, state and output."
)]
internal sealed class EditorPreviewsQuery(EditorPreviewModule previews) : EditorAsyncQuery<EditorPreviewSnapshot[]>
{
    /// <inheritdoc/>
    protected override Task<EditorPreviewSnapshot[]> CaptureAsync(EditorQueryContext context)
        => previews.CaptureAsync(context.offset, context.count);
}
