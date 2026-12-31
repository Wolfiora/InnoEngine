using System;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(SceneViewPanel.ID, "Scene", order: 210, menuPath: "Viewports")]
[Icon(EditorIcon.SCENE_VIEW_ID)]
internal sealed class SceneViewPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaViewport>
{
    internal const string ID = "rendering.scene-view";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Center;

    /// <inheritdoc/>
    protected override AvaloniaViewport CreateView(EditorContext context) => workbench().sceneView;
}
