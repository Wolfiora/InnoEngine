using System;
using System.Collections.Generic;
using Inno.Core.Logging;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorHistory
{
    internal sealed class HandlerUpdate(
        EditorHistory owner,
        IReadOnlyDictionary<string, EditorHistoryHandler> previous,
        IReadOnlyDictionary<string, EditorHistoryHandler> candidate
    ) {
        private bool m_activated;
        private bool m_finished;

        internal void Activate()
        {
            if (owner.m_isTransitioning)
            {
                throw new InvalidOperationException("History handlers cannot change during a history transition.");
            }
            if (m_finished)
            {
                throw new InvalidOperationException("History handler update is already finished.");
            }
            if (m_activated)
            {
                return;
            }
            owner.ReleaseAvailability();
            owner.m_handlers = candidate;
            m_activated = true;
        }

        internal void Rollback()
        {
            if (m_finished)
            {
                return;
            }
            if (m_activated)
            {
                owner.ReleaseAvailability();
                owner.m_handlers = previous;
            }
            m_finished = true;
        }

        internal void Complete()
        {
            if (m_finished)
            {
                return;
            }
            if (!m_activated)
            {
                throw new InvalidOperationException("History handler update has not been activated.");
            }
            m_finished = true;
            try
            {
                owner.DiscardRuntimeBoundEntries();
            }
            catch (Exception exception)
            {
                owner.m_log.Write(LogLevel.Error, "Editor history could not release reload-unsafe entries: {0}", [exception]);
            }
        }
    }

    private sealed record IsolationState(
        List<EditorHistoryOperation> undo,
        List<EditorHistoryOperation> redo,
        bool isFaulted,
        string? faultReason
    );

    private sealed class Isolation(
        EditorHistory owner,
        IsolationState state
    ) : IDisposable
    {
        private EditorHistory? m_owner = owner;

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        public void Dispose()
        {
            EditorHistory? current = m_owner;
            if (current is null)
            {
                return;
            }
            m_owner = null;
            current.EndIsolation(state);
        }
    }
}
