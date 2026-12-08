using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(GameViewPanel.C_ID, "Game", order: 220, menuPath: "Viewports")]
internal sealed class GameViewPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaViewport>
{
    internal const string C_ID = "rendering.game-view";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Center;

    internal override string panelGlyph => EditorIcons.GAMEPAD;

    /// <inheritdoc/>
    protected override AvaloniaViewport CreateView(EditorContext context) => workbench().gameView;
}
