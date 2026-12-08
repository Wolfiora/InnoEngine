using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

[EditorPanel(InspectorPanel.C_ID, "Inspector", order: 200, menuPath: "Workspace")]
internal sealed class InspectorPanel : EditorPanel
{
    internal const string C_ID = "scene.inspector";

    /// <inheritdoc/>
    protected override void OnDraw(EditorContext context) {}
}
