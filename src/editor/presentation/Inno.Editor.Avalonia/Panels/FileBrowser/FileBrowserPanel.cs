using System;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(FileBrowserPanel.ID, "File", order: 300, menuPath: "Content")]
[Icon(IconIDs.FOLDER)]
internal sealed class FileBrowserPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaFileBrowser>
{
    internal const string ID = "asset.file-browser";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Bottom;

    /// <inheritdoc/>
    protected override AvaloniaFileBrowser CreateView(EditorContext context) => workbench().fileBrowser;
}
