using System.Collections.Generic;

namespace Inno.Editor.Interactions;

[EditorQuery(
    "editor/panels",
    description = "Lists declared Editor panels and whether each is open."
)]
internal sealed class EditorPanelsQuery(IEditorQueries queries) : EditorQuery<IReadOnlyList<EditorPanelSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorPanelSnapshot> Capture(EditorQueryContext context)
        => queries.GetPanels(context.offset, context.count);
}
