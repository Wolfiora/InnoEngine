using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    "play/previews",
    description = "Lists isolated scene preview sessions with their source, state and output."
)]
internal sealed class EditorPreviewsQuery(EditorPreviewModule previews) : EditorQuery<IReadOnlyList<EditorPreviewSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorPreviewSnapshot> Capture(EditorQueryContext context)
        => previews.Capture().Skip(context.offset).Take(context.count).ToArray();
}
