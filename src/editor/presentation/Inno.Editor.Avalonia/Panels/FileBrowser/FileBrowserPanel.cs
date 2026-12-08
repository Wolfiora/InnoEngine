using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(FileBrowserPanel.C_ID, "File", order: 300, menuPath: "Content")]
internal sealed class FileBrowserPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaFileBrowser>
{
    internal const string C_ID = "asset.file-browser";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Bottom;

    internal override string panelGlyph => EditorIcons.FOLDER;

    /// <inheritdoc/>
    protected override AvaloniaFileBrowser CreateView(EditorContext context) => workbench().fileBrowser;
}
