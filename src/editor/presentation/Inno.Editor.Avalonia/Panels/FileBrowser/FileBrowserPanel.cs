using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

[EditorPanel(FileBrowserPanel.C_ID, "File", order: 300, menuPath: "Content")]
internal sealed class FileBrowserPanel : EditorPanel
{
    internal const string C_ID = "asset.file-browser";

    /// <inheritdoc/>
    protected override void OnDraw(EditorContext context) {}
}
