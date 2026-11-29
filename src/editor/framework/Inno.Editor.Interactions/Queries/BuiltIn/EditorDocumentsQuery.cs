using System.Collections.Generic;

namespace Inno.Editor.Interactions;

[EditorQuery(
    "editor/documents",
    description = "Lists open Editor documents and whether they have unsaved changes."
)]
internal sealed class EditorDocumentsQuery(IEditorQueries queries) : EditorQuery<IReadOnlyList<EditorDocumentSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorDocumentSnapshot> Capture(EditorQueryContext context)
        => queries.GetDocuments(context.offset, context.count);
}
