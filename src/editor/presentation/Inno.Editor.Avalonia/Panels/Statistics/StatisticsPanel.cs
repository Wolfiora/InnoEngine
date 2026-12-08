using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(StatisticsPanel.C_ID, "Stats", order: 500, menuPath: "Diagnostics")]
internal sealed class StatisticsPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaStatistics>
{
    internal const string C_ID = "diagnostics.stats";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Bottom;

    internal override string panelGlyph => EditorIcons.STATS;

    /// <inheritdoc/>
    protected override AvaloniaStatistics CreateView(EditorContext context) => workbench().statistics;
}
