using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(InspectorPanel.ID, "Inspector", order: 200, menuPath: "Workspace")]
[Icon(IconIDs.INSPECTOR)]
internal sealed class InspectorPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<Control>
{
    internal const string ID = "scene.inspector";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Right;

    /// <inheritdoc/>
    protected override Control CreateView(EditorContext context) => workbench().inspector.panel;

    /// <inheritdoc/>
    protected override void Capture(EditorState state) => state.Set("collectionOrder", workbench().inspector.collectionOrders);

    /// <inheritdoc/>
    protected override void Restore(EditorState state)
        => workbench().inspector.collectionOrders = state.Get("collectionOrder", new Dictionary<string, string[]>(StringComparer.Ordinal));
}
