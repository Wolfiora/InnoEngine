using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

[EditorPanel(GameViewPanel.C_ID, "Game", order: 220, menuPath: "Viewports")]
internal sealed class GameViewPanel : EditorPanel
{
    internal const string C_ID = "rendering.game-view";

    /// <inheritdoc/>
    protected override void OnDraw(EditorContext context) {}
}
