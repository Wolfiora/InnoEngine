using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(InspectorPanel.C_ID, "Inspector", order: 200, menuPath: "Workspace")]
internal sealed class InspectorPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaInspector>
{
    internal const string C_ID = "scene.inspector";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Right;

    internal override string panelGlyph => EditorIcons.INSPECTOR;

    /// <inheritdoc/>
    protected override AvaloniaInspector CreateView(EditorContext context) => workbench().inspector;
}
