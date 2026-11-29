namespace Inno.Editor.Interactions;

[EditorQuery("editor/history")]
internal sealed class EditorHistoryQuery(IEditorQueries queries) : EditorQuery<EditorHistorySnapshot>
{
    /// <inheritdoc/>
    protected override EditorHistorySnapshot Capture(EditorQueryContext context) => queries.GetHistory();
}
