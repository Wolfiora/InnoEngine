using System.Collections.Generic;

namespace Inno.Editor.Interactions;

[EditorQuery(
    "editor/diagnostics",
    description = "Lists recent Editor diagnostics."
)]
internal sealed class EditorDiagnosticsQuery(IEditorQueries queries) : EditorQuery<IReadOnlyList<EditorDiagnosticSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorDiagnosticSnapshot> Capture(EditorQueryContext context)
        => queries.GetDiagnostics(context.offset, context.count);
}
