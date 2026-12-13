using System;
using Inno.Core.Collections;
using Inno.Editor.Interactions;

namespace Inno.Editor.Graph;

internal sealed class GraphHistoryTransition
{
    private readonly GraphHistoryCodec m_graphHistoryCodec = new();
    private readonly GraphHistoryDocumentCodec m_graphHistoryDocumentCodec = new();

    /// <summary>
    /// Applies a validated change atomically at the caller-controlled commit point.
    /// </summary>
    /// <param name="module">
    /// The module consumed by apply; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="change">
    /// The neutral change payload to query or apply.
    /// </param>
    /// <param name="direction">
    /// The history direction that determines which state is applied.
    /// </param>
    /// <returns>
    /// The validated graph history transition result that represents the completed operation.
    /// </returns>
    public GraphHistoryTransitionResult Apply(
        GraphEditorModule module,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        try
        {
            GraphHistoryData data = m_graphHistoryCodec.Decode(change.payload.ReadBytes(), module.serialization);
            if (!module.TryResolve(data.documentID, out GraphDocumentSession? session) || session is null)
            {
                return new GraphHistoryTransitionResult(
                    new EditorHistoryResult($"Graph document '{data.documentID}' is not open."),
                    false
                );
            }

            GraphDocument original = session.document.Clone();
            byte[] content = direction == EditorHistoryDirection.Undo ? data.before : data.after;
            try
            {
                session.document.ReplaceContents(m_graphHistoryDocumentCodec.Decode(content, module.serialization));
                session.Advance(content);
                return new GraphHistoryTransitionResult(new EditorHistoryResult(), false);
            }
            catch (Exception exception)
            {
                try
                {
                    session.document.ReplaceContents(original);
                }
                catch (Exception rollbackException)
                {
                    return new GraphHistoryTransitionResult(
                        new EditorHistoryResult(
                            $"Graph transition failed: {exception.Message} Rollback failed: {rollbackException.Message}"
                        ),
                        true
                    );
                }

                return new GraphHistoryTransitionResult(new EditorHistoryResult(exception.Message), false);
            }
        }
        catch (Exception exception)
        {
            return new GraphHistoryTransitionResult(
                new EditorHistoryResult($"Graph History payload is invalid: {exception.Message}"),
                false
            );
        }
    }
}

internal readonly record struct GraphHistoryTransitionResult(
    EditorHistoryResult result,
    bool stateIntegrityLost
);
