using System;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(ID, "Editor Modules", order: 210, menuPath: "Workspace", defaultOpen: false)]
[Icon(IconIDs.LAYER)]
internal sealed class EditorModulesPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaEditorModules>
{
    internal const string ID = "editor.modules";
    internal const string SELECTION_PREFIX = "editor.module/";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Left;

    /// <inheritdoc/>
    protected override AvaloniaEditorModules CreateView(EditorContext context) => workbench().editorModules;
}
