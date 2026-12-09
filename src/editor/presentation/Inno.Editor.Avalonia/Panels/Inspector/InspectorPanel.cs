using System;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(InspectorPanel.ID, "Inspector", order: 200, menuPath: "Workspace")]
[Icon(IconIDs.INSPECTOR)]
internal sealed class InspectorPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaInspector>
{
    internal const string ID = "scene.inspector";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Right;

    /// <inheritdoc/>
    protected override AvaloniaInspector CreateView(EditorContext context) => workbench().inspector;
}
