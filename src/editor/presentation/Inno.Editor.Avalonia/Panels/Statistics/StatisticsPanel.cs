using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

[EditorPanel(StatisticsPanel.C_ID, "Stats", order: 500, menuPath: "Diagnostics")]
internal sealed class StatisticsPanel : EditorPanel
{
    internal const string C_ID = "diagnostics.stats";

    /// <inheritdoc/>
    protected override void OnDraw(EditorContext context) {}
}
