using System.Collections.Generic;

namespace Inno.Editor.Interactions;

[EditorQuery("editor/operations")]
internal sealed class EditorOperationsQuery(IEditorQueries queries) : EditorQuery<IReadOnlyList<EditorOperationSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorOperationSnapshot> Capture(EditorQueryContext context) => queries.GetOperations();
}
