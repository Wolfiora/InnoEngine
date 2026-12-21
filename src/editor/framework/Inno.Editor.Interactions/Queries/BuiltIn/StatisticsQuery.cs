using System.Collections.Generic;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

[EditorQuery("editor/statistics", description = "Reads frame timing samples and the current feature statistics.")]
internal sealed class StatisticsQuery(EditorContext editor) : EditorQuery<StatisticsSnapshot>
{
    /// <inheritdoc/>
    protected override StatisticsSnapshot Capture(EditorQueryContext context)
    {
        EditorStatistics statistics = editor.statistics;
        return new StatisticsSnapshot(
            statistics.frameDeltaTime,
            statistics.framesPerSecond,
            statistics.frameTimes.ToArray(),
            statistics.frameRates.ToArray(),
            statistics.GetSnapshot()
        );
    }
}

internal sealed record StatisticsSnapshot(
    float frameDeltaTime,
    float framesPerSecond,
    float[] frameTimes,
    float[] frameRates,
    IReadOnlyList<EditorStatistic> features
);
