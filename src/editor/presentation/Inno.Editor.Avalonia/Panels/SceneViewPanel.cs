using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(SceneViewPanel.C_ID, "Scene", order: 210, menuPath: "Viewports")]
internal sealed class SceneViewPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaViewport>
{
    internal const string C_ID = "rendering.scene-view";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Center;

    internal override string panelGlyph => EditorIcons.SCENE;

    /// <inheritdoc/>
    protected override AvaloniaViewport CreateView(EditorContext context) => workbench().sceneView;
}
