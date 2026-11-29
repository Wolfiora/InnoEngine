namespace Inno.Editor.Interactions;

[EditorQuery(
    "editor/selection",
    description = "Lists the current Editor selection as stable references."
)]
internal sealed class EditorSelectionQuery(IEditorQueries queries) : EditorQuery<EditorSelectionSnapshot>
{
    /// <inheritdoc/>
    protected override EditorSelectionSnapshot Capture(EditorQueryContext context) => queries.GetSelection();
}
