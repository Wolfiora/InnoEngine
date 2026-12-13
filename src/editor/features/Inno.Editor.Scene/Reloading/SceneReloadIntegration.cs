using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Editor.Scene;

/// <summary>
/// Participates in reload for one attached Edit workspace and its diagnostic source.
/// </summary>
internal sealed class SceneReloadIntegration : IEditorReloadParticipant
{
    private readonly RuntimeSession m_runtimeSession;
    private readonly SceneReloadService m_reload;
    private readonly SceneStateDiagnosticPublisher m_publisher;

    internal SceneReloadIntegration(
        RuntimeSession runtimeSession,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets,
        SceneStateDiagnosticPublisher publisher
    ) {
        m_runtimeSession = runtimeSession;
        m_publisher = publisher;
        m_reload = new SceneReloadService(runtimeSession.scenes, serialization, assets);
    }

    /// <summary>
    /// Captures an immutable snapshot of the current observable state.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The transaction that migrates this workspace's loaded scenes.
    /// </returns>
    public IGenerationChange Capture(AssemblyReloadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        using IDisposable scope = m_runtimeSession.EnterExecutionScope();
        TypeCacheReloadContext typeReload = context.GetContext<TypeCacheReloadContext>();
        return new SceneReloadTransaction(m_runtimeSession, m_reload.Capture(typeReload), m_publisher);
    }

    /// <summary>
    /// Recomputes diagnostics from the current candidate without publishing partial state.
    /// </summary>
    public void RefreshDiagnostics()
    {
        using IDisposable scope = m_runtimeSession.EnterExecutionScope();
        m_publisher.PublishMissingElements(m_runtimeSession.scenes.loadedScenes);
    }

    private sealed class SceneReloadTransaction(
        RuntimeSession runtimeSession,
        ISceneReloadStateTransfer migration,
        SceneStateDiagnosticPublisher publisher
    ) : IGenerationChange
    {
        private IReadOnlyList<object> m_retiredOwners = [];

        /// <summary>
        /// Builds and validates candidate state without changing the active generation.
        /// </summary>
        public void PrepareForActivation()
        {
            using IDisposable scope = runtimeSession.EnterExecutionScope();
            migration.PrepareForActivation();
            m_retiredOwners = migration.retiredObjects;
        }

        /// <summary>
        /// Applies a validated change atomically at the caller-controlled commit point.
        /// </summary>
        public void Apply()
        {
            using IDisposable scope = runtimeSession.EnterExecutionScope();
            migration.Apply();
        }

        /// <summary>
        /// Finalizes candidate activation and releases temporary transaction state.
        /// </summary>
        public void Complete()
        {
            using IDisposable scope = runtimeSession.EnterExecutionScope();
            foreach (object retiredObject in m_retiredOwners)
            {
                runtimeSession.StopCoroutines(retiredObject);
            }
            m_retiredOwners = [];
            migration.Complete();
            publisher.PublishReload(migration.diagnostics);
            publisher.PublishMissingElements(runtimeSession.scenes.loadedScenes);
        }

        /// <summary>
        /// Restores the state captured before the current transaction began.
        /// </summary>
        public void RollbackStructure()
        {
            using IDisposable scope = runtimeSession.EnterExecutionScope();
            migration.RollbackStructure();
        }

        /// <summary>
        /// Restores the state captured before the current transaction began.
        /// </summary>
        public void RestorePreviousState()
        {
            using IDisposable scope = runtimeSession.EnterExecutionScope();
            m_retiredOwners = [];
            migration.RestorePreviousState();
            publisher.PublishMissingElements(runtimeSession.scenes.loadedScenes);
        }
    }
}
