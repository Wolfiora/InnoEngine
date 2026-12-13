using System;
using System.Diagnostics;
using Inno.Editor.Interactions;

namespace Inno.Editor.Graph;

[EditorHistoryHandler(GraphHistoryData.KIND)]
internal sealed class GraphHistoryHandler(GraphEditorModule module) : EditorHistoryHandler
{
    private readonly GraphHistoryCodec m_graphHistoryCodec = new();
    private readonly GraphHistoryTransition m_graphHistoryTransition = new();

    /// <summary>
    /// Validates the neutral protocol independently of the current target state.
    /// </summary>
    /// <param name="change">
    /// The borrowed history payload.
    /// </param>
    protected override void Validate(EditorHistoryChange change)
        => _ = m_graphHistoryCodec.Decode(change.payload.ReadBytes(), module.serialization);

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <param name="change">
    /// The neutral change payload to query or apply.
    /// </param>
    /// <param name="direction">
    /// The history direction that determines which state is applied.
    /// </param>
    /// <returns>
    /// The validated editor history availability that represents the completed operation.
    /// </returns>
    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        _ = context;
        _ = direction;
        try
        {
            GraphHistoryData data = m_graphHistoryCodec.Decode(change.payload.ReadBytes(), module.serialization);
            return module.TryResolve(data.documentID, out _)
                   ? new EditorHistoryAvailability()
                   : new EditorHistoryAvailability($"Graph document '{data.documentID}' is not open.");
        }
        catch (Exception exception)
        {
            return new EditorHistoryAvailability($"Graph History payload is invalid: {exception.Message}");
        }
    }

    /// <summary>
    /// Applies a validated change atomically at the caller-controlled commit point.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <param name="change">
    /// The neutral change payload to query or apply.
    /// </param>
    /// <param name="direction">
    /// The history direction that determines which state is applied.
    /// </param>
    /// <returns>
    /// The validated editor history result that represents the completed operation.
    /// </returns>
    protected override EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        _ = context;
        GraphHistoryTransitionResult transition = m_graphHistoryTransition.Apply(module, change, direction);
        return transition.stateIntegrityLost
               ? StateIntegrityFailure(transition.result.message)
               : transition.result;
    }

    /// <summary>
    /// Attempts to merge without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="older">
    /// The earlier history payload considered for coalescing.
    /// </param>
    /// <param name="newer">
    /// The later history payload considered for coalescing.
    /// </param>
    /// <param name="merged">
    /// Receives the neutral coalesced payload when merging succeeds.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    protected override bool TryMerge(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) {
        merged = null;
        if (older.mergeKey is null || !StringComparer.Ordinal.Equals(older.mergeKey, newer.mergeKey))
        {
            return false;
        }

        try
        {
            GraphHistoryData previous = m_graphHistoryCodec.Decode(older.payload.ReadBytes(), module.serialization);
            GraphHistoryData current = m_graphHistoryCodec.Decode(newer.payload.ReadBytes(), module.serialization);
            if (previous.documentID != current.documentID
                || Stopwatch.GetElapsedTime(previous.timestamp, current.timestamp).TotalSeconds > 1.0
            ) {
                return false;
            }

            var combined = new GraphHistoryData(previous.documentID, previous.before, current.after, current.timestamp);
            merged = new EditorHistoryChange(
                GraphHistoryData.KIND,
                new EditorHistoryPayload(m_graphHistoryCodec.Encode(combined)),
                older.mergeKey
            );
            return true;
        }
        catch (Exception)
        {
            // A payload that cannot be decoded is not merged. The two changes stay separate.
            return false;
        }
    }
}
