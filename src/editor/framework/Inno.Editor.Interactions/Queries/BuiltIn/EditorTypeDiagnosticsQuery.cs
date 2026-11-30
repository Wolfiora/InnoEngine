using System;
using System.Collections.Generic;

namespace Inno.Editor.Interactions;

[EditorQuery(
    "editor/type-diagnostics",
    description = "Lists diagnostics recorded for the extension type identified by the argument."
)]
internal sealed class EditorTypeDiagnosticsQuery(IEditorQueries queries) : EditorQuery<Guid, IReadOnlyList<EditorDiagnosticSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorDiagnosticSnapshot> Capture(EditorQueryContext<Guid> context)
        => queries.GetDiagnosticsForType(context.argument, context.offset, context.count);
}
