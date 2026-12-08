using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

[EditorPanel(HierarchyPanel.C_ID, "Hierarchy", order: 100, menuPath: "Workspace")]
internal sealed class HierarchyPanel : EditorPanel
{
    internal const string C_ID = "scene.hierarchy";

    /// <inheritdoc/>
    protected override void OnDraw(EditorContext context) {}
}
