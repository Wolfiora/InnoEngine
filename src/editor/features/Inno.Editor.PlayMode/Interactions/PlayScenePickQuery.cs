using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    "play-mode/pick-scene",
    description = "Polls a normalized point on a specific published Scene frame. Repeat the same request while pending."
)]
internal sealed class PlayScenePickQuery(
    SceneQueries queries,
    EditorPlayModeLoop loop
) : EditorQuery<PlayScenePoint, PlaySceneHit>
{
    private readonly Dictionary<(Guid, long, ulong, ulong, float, float), Task<ScenePickResult>> m_reads = [];

    /// <inheritdoc/>
    protected override PlaySceneHit Capture(EditorQueryContext<PlayScenePoint> context)
    {
        PlayScenePoint point = context.argument;
        if (point.sessionID != loop.sessionID || point.generation != loop.generation)
        {
            throw new ArgumentException("The Play session changed.");
        }
        (Guid, long, ulong, ulong, float, float) key = (
            point.sessionID,
            point.generation,
            point.resourceEpoch,
            point.sequence,
            point.x,
            point.y
        );
        if (!m_reads.TryGetValue(key, out Task<ScenePickResult>? read))
        {
            if (m_reads.Count >= 16)
            {
                KeyValuePair<(Guid, long, ulong, ulong, float, float), Task<ScenePickResult>> completed = m_reads.FirstOrDefault(
                    item => item.Value.IsCompleted
                );
                if (completed.Value is null)
                {
                    throw new InvalidOperationException("All Scene picks are busy.");
                }
                m_reads.Remove(completed.Key);
            }
            read = queries.PickSceneAsync(
                point.sessionID,
                point.generation,
                ScriptExecutionViewports.SCENE,
                point.resourceEpoch,
                point.sequence,
                point.x,
                point.y
            ).AsTask();
            m_reads.Add(key, read);
        }
        if (!read.IsCompleted)
        {
            return new PlaySceneHit(true, null);
        }
        m_reads.Remove(key);
        return new PlaySceneHit(false, read.GetAwaiter().GetResult());
    }
}

internal sealed record PlaySceneHit(
    bool pending,
    ScenePickResult? result
);
