using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(C_ID, "Editor Modules", order: 210, menuPath: "Workspace", defaultOpen: false)]
internal sealed class EditorModulesPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaEditorModules>
{
    internal const string C_ID = "editor.modules";
    internal const string C_SELECTION_PREFIX = "editor.module/";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Left;

    internal override string panelGlyph => EditorIcons.INNO;

    /// <inheritdoc/>
    protected override AvaloniaEditorModules CreateView(EditorContext context) => workbench().editorModules;
}
