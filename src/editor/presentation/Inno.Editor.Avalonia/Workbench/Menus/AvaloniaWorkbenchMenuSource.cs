using System.Linq;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorMenuSource("editor/main-menu")]
internal sealed class AvaloniaWorkbenchMenuSource : EditorMenuSource
{
    /// <inheritdoc/>
    public override void Build(
        EditorMenuContext context,
        EditorMenuBuilder builder
    ) {
        builder.AddGroup("File", order: 0);
        builder.AddGroup("Edit", order: 100);
        builder.AddGroup("Create", order: 200);
        builder.AddGroup("View", order: 300);
        builder.AddGroup("Window", order: 400);
        builder.AddGroup("Tools", order: 500);
        builder.AddGroup("Help", order: 600);
        foreach (
            EditorPanelAttribute panel in context.interactions.GetPanelDeclarations<HierarchyPanel>()
                .Concat(context.interactions.GetPanelDeclarations<InspectorPanel>())
                .Concat(context.interactions.GetPanelDeclarations<SceneViewPanel>())
                .Concat(context.interactions.GetPanelDeclarations<GameViewPanel>())
                .Concat(context.interactions.GetPanelDeclarations<ShaderGraphPanel>())
                .Concat(context.interactions.GetPanelDeclarations<FileBrowserPanel>())
                .Concat(context.interactions.GetPanelDeclarations<ConsolePanel>())
                .Concat(context.interactions.GetPanelDeclarations<StatisticsPanel>())
                .Concat(context.interactions.GetPanelDeclarations<EditorContentPanel>())
                .Concat(context.interactions.GetPanelDeclarations<AvaloniaEditorPanel>())
        ) {
            string path = string.IsNullOrEmpty(panel.menuPath) ? "Window/" + panel.title : "Window/" + panel.menuPath + "/" + panel.title;
            builder.Add(path, "editor/toggle-panel", panel.order, panel.separatorBefore, panel.id);
        }
    }
}
