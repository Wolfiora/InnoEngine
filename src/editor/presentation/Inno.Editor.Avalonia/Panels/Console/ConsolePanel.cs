using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

[EditorPanel(ConsolePanel.C_ID, "Console", order: 400, menuPath: "Diagnostics")]
internal sealed class ConsolePanel : EditorPanel
{
    internal const string C_ID = "diagnostics.console";

    /// <inheritdoc/>
    protected override void OnDraw(EditorContext context) {}
}
