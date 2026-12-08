using System;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(HierarchyPanel.ID, "Hierarchy", order: 100, menuPath: "Workspace")]
[Icon(IconIDs.HIERARCHY)]
internal sealed class HierarchyPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaHierarchy>
{
    internal const string ID = "scene.hierarchy";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Left;

    /// <inheritdoc/>
    protected override AvaloniaHierarchy CreateView(EditorContext context) => workbench().hierarchy;
}
