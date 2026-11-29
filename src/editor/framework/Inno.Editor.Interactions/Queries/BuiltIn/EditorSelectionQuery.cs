namespace Inno.Editor.Interactions;

[EditorQuery("editor/selection")]
internal sealed class EditorSelectionQuery(IEditorQueries queries) : EditorQuery<EditorSelectionSnapshot>
{
    /// <inheritdoc/>
    protected override EditorSelectionSnapshot Capture(EditorQueryContext context) => queries.GetSelection();
}
