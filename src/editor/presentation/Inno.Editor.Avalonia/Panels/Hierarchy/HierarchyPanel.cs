using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(HierarchyPanel.C_ID, "Hierarchy", order: 100, menuPath: "Workspace")]
internal sealed class HierarchyPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaHierarchy>
{
    internal const string C_ID = "scene.hierarchy";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Left;

    internal override string panelGlyph => EditorIcons.HIERARCHY;

    /// <inheritdoc/>
    protected override AvaloniaHierarchy CreateView(EditorContext context) => workbench().hierarchy;
}
