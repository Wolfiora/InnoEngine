using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Diagnostics;

[EditorQuery(
    "editor/logs",
    description = "Lists retained Console logs and diagnostics after a sequence cursor at or above a minimum level, "
                  + "with source location, stack trace and session."
)]
internal sealed class EditorLogsQuery(IEditorConsole console) : EditorQuery<EditorLogFilter, IReadOnlyList<EditorLogSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorLogSnapshot> Capture(EditorQueryContext<EditorLogFilter> context)
        => EditorLogSnapshot.Select(console.Capture(), context.argument)
            .Skip(context.offset)
            .Take(context.count)
            .ToArray();
}
