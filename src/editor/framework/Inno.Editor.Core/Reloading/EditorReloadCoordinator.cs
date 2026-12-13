using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Inno.Core.Execution;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Scripting.Reload;

namespace Inno.Editor.Core;

/// <summary>
/// Coordinates weakly registered editor feature migrations around atomic assembly reload sessions.
/// </summary>
public sealed class EditorReloadCoordinator : IScriptReloadCoordinator
{
    private readonly List<ParticipantReference> m_participants = [];
    private readonly List<GuardReference> m_guards = [];
    private readonly object m_sync = new();
    private readonly Action<Action> m_atBoundary;
    private WeakReference<ScriptAuthoringSession>? m_authoring;
    private WeakReference<IEditorAuthoringProjection>? m_projection;

    /// <summary>
    /// Creates a coordinator for a host that already drives script updates between runtime frames.
    /// </summary>
    public EditorReloadCoordinator()
        : this(static action => action()) {}

    /// <summary>
    /// Creates a coordinator for a host that compiles scripts while a product frame is open.
    /// </summary>
    /// <param name="atBoundary">
    /// Schedules a callback on the owner thread after all active host and session frames close.
    /// </param>
    public EditorReloadCoordinator(Action<Action> atBoundary)
    {
        ArgumentNullException.ThrowIfNull(atBoundary);
        m_atBoundary = atBoundary;
    }

    /// <summary>
    /// Attaches the workbench to this project's current and future authoring generations.
    /// </summary>
    /// <param name="projection">
    /// The host registry, weakly held for the lifetime of this workbench.
    /// </param>
    public void AttachAuthoring(IEditorAuthoringProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        if (m_authoring?.TryGetTarget(out ScriptAuthoringSession? session) == true && session.manifest is { } manifest)
        {
            IGenerationChange change = projection.Prepare(session, manifest);
            try
            {
                change.PrepareForActivation();
                change.Apply();
            }
            catch
            {
                change.RollbackStructure();
                change.RestorePreviousState();
                throw;
            }
            change.Complete();
        }
        m_projection = new WeakReference<IEditorAuthoringProjection>(projection);
    }

    /// <summary>
    /// Releases a retiring workbench's registration.
    /// </summary>
    /// <param name="projection">
    /// The retiring registry.
    /// </param>
    public void DetachAuthoring(IEditorAuthoringProjection projection)
    {
        if (m_projection?.TryGetTarget(out IEditorAuthoringProjection? current) == true && projection == current)
        {
            m_projection = null;
        }
    }

    /// <inheritdoc/>
    public IGenerationChange? PrepareAuthoring(
        ScriptAuthoringSession session,
        AuthoringManifest manifest
    ) => m_projection?.TryGetTarget(out IEditorAuthoringProjection? owner) == true ? owner.Prepare(session, manifest) : null;

    /// <inheritdoc/>
    public void AuthoringPublished(ScriptAuthoringSession session) => m_authoring = new WeakReference<ScriptAuthoringSession>(session);

    /// <summary>
    /// Schedules a completed candidate for consideration at the host's next safe activation point.
    /// </summary>
    /// <param name="activate">
    /// The owner's callback, which must recheck admission when invoked.
    /// </param>
    public void AtFrameBoundary(Action activate)
    {
        ArgumentNullException.ThrowIfNull(activate);
        m_atBoundary(activate);
    }

    /// <summary>
    /// Registers a weak admission guard without stopping its owner or creating a generation transaction.
    /// </summary>
    /// <param name="guard">
    /// The owner whose current state determines reload admission.
    /// </param>
    /// <returns>
    /// A caller-owned lease retaining the guard until registration is released.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The guard is null.
    /// </exception>
    public IDisposable RegisterGuard(IEditorReloadGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        lock (m_sync)
        {
            m_guards.RemoveAll(static reference => !reference.guard.TryGetTarget(out _));
            var registration = new GuardRegistration(this, Guid.NewGuid(), guard);
            m_guards.Add(new GuardReference(registration.id, new WeakReference<IEditorReloadGuard>(guard)));
            return registration;
        }
    }

    /// <summary>
    /// Queries whether every registered owner accepts an explicit reload request.
    /// </summary>
    /// <param name="reason">
    /// The first blocking reason, or null when the request is allowed.
    /// </param>
    /// <returns>
    /// True when all live guards permit a manual request.
    /// </returns>
    public bool CanRequestReload(out string? reason) => QueryGuards(manualRequest: true, out reason);

    /// <summary>
    /// Queries whether compilation and activation can proceed without interrupting a running session.
    /// </summary>
    /// <param name="reason">
    /// The first blocking reason, or null when activation is allowed.
    /// </param>
    /// <returns>
    /// True when all live guards permit generation work.
    /// </returns>
    public bool CanActivateReload(out string? reason) => QueryGuards(manualRequest: false, out reason);

    /// <summary>
    /// Registers an editor feature that owns generation-bound live state.
    /// </summary>
    /// <param name="participant">
    /// The feature participant. The coordinator retains only a weak reference to this instance.
    /// </param>
    /// <returns>
    /// A registration lease that strongly retains the participant until the lease is disposed.
    /// The coordinator itself retains only a weak reference.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="participant"/> is <see langword="null"/>.
    /// </exception>
    public IDisposable Register(IEditorReloadParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        lock (m_sync)
        {
            RemoveCollectedParticipants();
            var registration = new Registration(this, Guid.NewGuid(), participant);
            m_participants.Add(
                new ParticipantReference(registration.id, new WeakReference<IEditorReloadParticipant>(participant))
            );
            return registration;
        }
    }

    /// <summary>
    /// Applies one prepared assembly reload together with every registered editor feature migration.
    /// </summary>
    /// <param name="reload">
    /// The prepared assembly reload session to activate and complete.
    /// </param>
    /// <param name="externalChange">
    /// Content recovery prepared before type publication, applied before Editor recovery, and restored before old values.
    /// </param>
    /// <returns>
    /// A monitor that observes cooperative unloading of assemblies retired by the committed reload.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="reload"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="AggregateException">
    /// Thrown when activation fails and one or more feature or assembly rollback stages also fail.
    /// </exception>
    public IAssemblyUnloadProbe Execute(
        AssemblyReloadSession reload,
        IGenerationChange? externalChange = null
    ) {
        ArgumentNullException.ThrowIfNull(reload);
        if (!CanActivateReload(out string? reason))
        {
            throw new InvalidOperationException(reason ?? "An editor owner still prevents generation activation.");
        }
        IGenerationChange[] transactions = CaptureTransactions(reload.context);
        var publication = new EditorPublication(reload, externalChange);
        return reload.generations.Execute("editor assembly reload", publication, [publication, .. transactions]);
    }

    /// <summary>
    /// Requests every live participant to republish diagnostics derived from its current state.
    /// </summary>
    public void RefreshDiagnostics()
    {
        foreach (IEditorReloadParticipant participant in GetParticipants())
        {
            try
            {
                participant.RefreshDiagnostics();
            }
            catch (Exception pending) when (new RetirementFailure(pending).FindPending() is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                Trace.TraceError(
                    "Editor reload participant '{0}' failed to refresh diagnostics: {1}",
                    participant.GetType().FullName,
                    exception
                );
            }
        }
    }

    private IGenerationChange[] CaptureTransactions(AssemblyReloadContext context)
    {
        List<IEditorReloadParticipant> participants = GetParticipants();
        var transactions = new IGenerationChange[participants.Count];
        for (int i = 0; i < participants.Count; i++)
        {
            transactions[i] = new ParticipantChange(participants[i], context);
        }
        return transactions;
    }

    private List<IEditorReloadParticipant> GetParticipants()
    {
        List<IEditorReloadParticipant> participants = [];
        lock (m_sync)
        {
            RemoveCollectedParticipants();
            foreach (ParticipantReference reference in m_participants)
            {
                if (reference.participant.TryGetTarget(out IEditorReloadParticipant? participant))
                {
                    participants.Add(participant);
                }
            }
        }
        return participants;
    }

    private void RemoveCollectedParticipants() => m_participants.RemoveAll(static reference => !reference.participant.TryGetTarget(out _));

    private bool QueryGuards(
        bool manualRequest,
        out string? reason
    ) {
        lock (m_sync)
        {
            foreach (GuardReference reference in m_guards)
            {
                if (reference.guard.TryGetTarget(out IEditorReloadGuard? guard)
                    && !(manualRequest ? guard.canRequestReload : guard.canActivateReload)
                ) {
                    reason = guard.blockingReason ?? "Stop Play Mode before reloading scripts or Plugins.";
                    return false;
                }
            }
        }
        reason = null;
        return true;
    }

    private void Unregister(Guid registrationID)
    {
        lock (m_sync)
        {
            m_participants.RemoveAll(reference => reference.id == registrationID);
        }
    }

    private sealed class EditorPublication(
        AssemblyReloadSession reload,
        IGenerationChange? external
    ) : IGenerationPublication<IAssemblyUnloadProbe>, IGenerationChange
    {
        /// <summary>
        /// Publishes candidate assemblies before their external asset and settings generation.
        /// </summary>
        public void Activate()
        {
            reload.Activate();
            external?.Apply();
        }

        /// <summary>
        /// Commits the combined publication after all domain recovery participants succeeded.
        /// </summary>
        /// <returns>
        /// The weak monitor for the retired assembly generation.
        /// </returns>
        public IAssemblyUnloadProbe Complete() => reload.Complete();

        /// <summary>
        /// Restores old assemblies and external resolvers before domains restore their previous property values.
        /// </summary>
        public void Rollback()
        {
            List<Exception> failures = [];
            try
            {
                reload.Rollback();
            }
            catch (Exception pendingRetirement) when (new RetirementFailure(pendingRetirement).FindPending() is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
            try
            {
                external?.RestorePreviousState();
            }
            catch (Exception pendingRetirement) when (new RetirementFailure(pendingRetirement).FindPending() is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
            if (failures.Count > 0)
            {
                throw new AggregateException("Editor publication rollback was incomplete.", failures);
            }
        }

        void IGenerationChange.PrepareForActivation() => external?.PrepareForActivation();

        void IGenerationChange.Apply() {}

        void IGenerationChange.Complete() => external?.Complete();

        void IGenerationChange.RollbackStructure() => external?.RollbackStructure();

        void IGenerationChange.RestorePreviousState() {}
    }

    private sealed class ParticipantChange(
        IEditorReloadParticipant participant,
        AssemblyReloadContext context
    ) : IGenerationChange
    {
        private IGenerationChange? m_change;

        /// <summary>
        /// Prepares candidate state without changing the active generation.
        /// </summary>
        public void PrepareForActivation()
        {
            m_change = participant.Capture(context)
                ?? throw new InvalidOperationException($"Editor reload participant '{participant.GetType().FullName}' returned no change.");
            m_change.PrepareForActivation();
        }

        /// <summary>
        /// Applies the prepared state at the caller-controlled commit point.
        /// </summary>
        public void Apply() => m_change!.Apply();

        /// <summary>
        /// Completes the committed operation and releases temporary state.
        /// </summary>
        public void Complete()
        {
            m_change!.Complete();
            m_change = null;
        }

        /// <summary>
        /// Restores the state that existed before candidate activation began.
        /// </summary>
        public void RollbackStructure() => m_change?.RollbackStructure();

        /// <summary>
        /// Restores the state that existed before candidate activation began.
        /// </summary>
        public void RestorePreviousState()
        {
            m_change?.RestorePreviousState();
            m_change = null;
        }
    }

    private readonly record struct ParticipantReference(
        Guid id,
        WeakReference<IEditorReloadParticipant> participant
    );

    private readonly record struct GuardReference(
        Guid id,
        WeakReference<IEditorReloadGuard> guard
    );

    private sealed class GuardRegistration(
        EditorReloadCoordinator owner,
        Guid id,
        IEditorReloadGuard guard
    ) : IDisposable
    {
        private IEditorReloadGuard? m_guard = guard;

        /// <inheritdoc/>
        public void Dispose()
        {
            IEditorReloadGuard? retained = m_guard;
            if (retained is null)
            {
                return;
            }
            lock (owner.m_sync)
            {
                owner.m_guards.RemoveAll(reference => reference.id == id);
            }
            m_guard = null;
            GC.KeepAlive(retained);
        }

        internal Guid id { get; } = id;
    }

    private sealed class Registration : IDisposable
    {
        private readonly EditorReloadCoordinator m_owner;
        private IEditorReloadParticipant? m_participant;
        private bool m_disposed;

        internal Registration(
            EditorReloadCoordinator owner,
            Guid id,
            IEditorReloadParticipant participant
        ) {
            m_owner = owner;
            this.id = id;
            m_participant = participant;
        }

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        public void Dispose()
        {
            if (m_disposed)
            {
                return;
            }
            m_disposed = true;
            IEditorReloadParticipant? participant = m_participant;
            m_participant = null;
            m_owner.Unregister(id);
            GC.KeepAlive(participant);
        }

        internal Guid id { get; }
    }
}
