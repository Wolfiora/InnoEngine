using System;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(StatisticsPanel.ID, "Stats", order: 500, menuPath: "Diagnostics")]
[Icon(IconIDs.STATISTICS)]
internal sealed class StatisticsPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaStatistics>
{
    internal const string ID = "diagnostics.stats";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Bottom;

    /// <inheritdoc/>
    protected override AvaloniaStatistics CreateView(EditorContext context) => workbench().statistics;
}
