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
    private readonly EditorLogReader m_editorLogReader = new();

    /// <inheritdoc/>
    protected override IReadOnlyList<EditorLogSnapshot> Capture(EditorQueryContext<EditorLogFilter> context)
        => m_editorLogReader.Select(console.Capture(), context.argument)
            .Skip(context.offset)
            .Take(context.count)
            .ToArray();
}
