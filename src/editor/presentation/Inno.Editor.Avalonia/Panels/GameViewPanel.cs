using System;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(GameViewPanel.ID, "Game", order: 220, menuPath: "Viewports")]
[Icon(EditorIcon.GAME_VIEW_ID)]
internal sealed class GameViewPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaViewport>
{
    internal const string ID = "rendering.game-view";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Center;

    /// <inheritdoc/>
    protected override AvaloniaViewport CreateView(EditorContext context) => workbench().gameView;
}
