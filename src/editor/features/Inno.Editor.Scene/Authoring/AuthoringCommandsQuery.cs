using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery(
    "authoring/commands",
    description = "Lists versioned authoring commands available for the selected scene target."
)]
internal sealed class AuthoringCommandsQuery(
    SceneQueries scenes
) : EditorQuery<IReadOnlyList<AuthoringCommandSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<AuthoringCommandSnapshot> Capture(EditorQueryContext context)
        => scenes.Commands(context.target).Skip(context.offset).Take(context.count).ToArray();
}
