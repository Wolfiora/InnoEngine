using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

[EditorPanel(SceneViewPanel.C_ID, "Scene", order: 210, menuPath: "Viewports")]
internal sealed class SceneViewPanel : EditorPanel
{
    internal const string C_ID = "rendering.scene-view";

    /// <inheritdoc/>
    protected override void OnDraw(EditorContext context) {}
}
