using System.Collections.Generic;

namespace Inno.Editor.Interactions;

[EditorQuery(
    "editor/operations",
    description = "Lists pending continuous edits with their owner client, name and extension generation."
)]
internal sealed class EditorOperationsQuery(IEditorQueries queries) : EditorQuery<IReadOnlyList<EditorOperationSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorOperationSnapshot> Capture(EditorQueryContext context) => queries.GetOperations();
}
