using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Editor.Interactions;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

internal sealed partial class EditorSceneWorkspace
{
    private ulong m_projectionVersion;

    (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) IEditorScenePlayMode.CaptureStartSceneSet(
        int maximumScenes,
        int maximumBytes,
        CancellationToken cancellationToken
    ) {
        EnsureAvailable();
        if (m_isPreparingPlayMode || m_playModeSession is not null)
        {
            throw new InvalidOperationException("An editor Play Mode scene session is already active.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(maximumScenes);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();
        m_isPreparingPlayMode = true;
        try
        {
            Refresh();
            return m_runtimeSession.CaptureSceneSet(maximumScenes, maximumBytes, cancellationToken);
        }
        finally
        {
            m_isPreparingPlayMode = false;
        }
    }

    IDisposable IEditorScenePlayMode.BeginPlayMode(ScriptExecutionSession execution)
    {
        EnsureAvailable();
        ArgumentNullException.ThrowIfNull(execution);
        if (execution.active is null)
        {
            throw new InvalidOperationException("A Play projection requires a published worker.");
        }
        if (m_isPreparingPlayMode || m_playModeSession is not null)
        {
            throw new InvalidOperationException("An editor Play Mode scene session is already active.");
        }
        Guid? selectedSceneObjectID = GetSelectedSceneObjectID();
        var session = new PlayModeLease(this, selectedSceneObjectID, execution);
        m_playModeSession = session;
        try
        {
            if (selectedSceneObjectID is not null)
            {
                m_selection?.SetSelection(null);
            }
            return session;
        }
        catch
        {
            m_playModeSession = null;
            session.Dispose();
            throw;
        }
    }

    internal PlaySceneProjection? playHierarchy => m_playModeSession?.hierarchy;

    private void ReleasePlayModeLease(PlayModeLease session)
    {
        if (!ReferenceEquals(m_playModeSession, session))
        {
            return;
        }
        object? runtimeSelection = m_selection?.selectedTarget;
        m_playModeSession = null;
        try
        {
            if (runtimeSelection is EngineObject or EditorObjectReference
                || runtimeSelection is null && session.editSelectionID is not null
            ) {
                RestoreSelection(session.editSelectionID, selectActiveSceneWhenMissing: false);
            }
        }
        catch
        {
            m_playModeSession = session;
            throw;
        }
    }

    private sealed class PlayModeLease(
        EditorSceneWorkspace workspace,
        Guid? selectedSceneObject,
        ScriptExecutionSession execution
    ) : IDisposable
    {
        private ScriptExecutionIdentity? m_selectionHandoff = execution.active;
        private bool m_disposed;

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        public void Dispose()
        {
            if (m_disposed)
            {
                return;
            }
            workspace.ReleasePlayModeLease(this);
            hierarchy.Dispose();
            m_disposed = true;
        }

        internal Guid? editSelectionID { get; } = selectedSceneObject;

        internal PlaySceneProjection hierarchy { get; } = new(
            execution,
            workspace.types,
            workspace.m_selection as IEditorInteractionHost,
            () => ++workspace.m_projectionVersion
        );

        internal void PumpProjection()
        {
            hierarchy.PumpInspection();
            if (m_selectionHandoff is not { } initial)
            {
                return;
            }
            if (execution.active != initial)
            {
                m_selectionHandoff = null;
            }
            else if (execution.hierarchy is { } baseline && baseline.identity == initial)
            {
                m_selectionHandoff = null;
                if (editSelectionID is Guid id && workspace.m_selection is { selectedTarget: null } selection
                    && hierarchy.FindInitialSelection(id) is { } target
                ) {
                    selection.SetSelection(target);
                }
            }
        }
    }
}
