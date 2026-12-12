using System;
using Avalonia.Controls;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(CodeEditorPanel.ID, "Code Editor", order: 231, defaultOpen: false, menuPath: "Authoring")]
[Icon(IconIDs.CODE_EDITOR)]
internal sealed class CodeEditorPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaCodeEditor>
{
    internal const string ID = "authoring.code-editor";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Center;

    /// <inheritdoc/>
    protected override AvaloniaCodeEditor CreateView(EditorContext context) => workbench().CreateCodeEditor();

    internal override void DrawControl(Control view)
        => ((AvaloniaCodeEditor)view).Advance(workbench().TakeCodeDocumentToOpen());
}
