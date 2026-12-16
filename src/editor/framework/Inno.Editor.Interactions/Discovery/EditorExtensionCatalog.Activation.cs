using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Collections;
using Inno.Editor.Core;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    /// <summary>
    /// Validates and prepares a candidate snapshot before it can become active.
    /// </summary>
    /// <param name="previous">
    /// The previous consumed by on activating; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="candidate">
    /// The candidate consumed by on activating; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    protected override void OnActivating(
        Snapshot? previous,
        Snapshot candidate
    ) {
        if (m_activation is not null)
        {
            throw new InvalidOperationException("An extension generation transition is already active.");
        }
        m_interactions.RetireClientEdit();
        m_interactions.PrepareOperation();
        if (previous is not null)
        {
            RunInGeneration(previous, m_interactions.RetireSceneViewports);
            CapturePanelStates(previous);
            RunInGeneration(previous, () => m_state.Save(GetAvailableState(previous), GetAvailablePanels(previous)));
        }
        HashSet<object> existing = previous is null
                                   ? new HashSet<object>(ReferenceEqualityComparer.Instance)
                                   : new HashSet<object>(previous.instances, ReferenceEqualityComparer.Instance);
        EditorHistory.HandlerUpdate handlers = m_interactions.historyHost.PrepareHandlerUpdate(
            CreateHistoryHandlerMap(candidate.historyHandlers)
        );
        var activation = new ActivationState(previous, candidate, existing, handlers);
        m_activation = activation;
        m_staging = candidate;
        m_interactions.PrepareGenerationTransition(candidate.modules.Select(item => item.module));
        handlers.Activate();
        if (previous is not null)
        {
            foreach (ModuleRegistration registration in candidate.modules)
            {
                if (existing.Contains(registration.module) && previous.startedModules.Contains(registration.module))
                {
                    candidate.startedModules.Add(registration.module);
                }
            }
            foreach (ModuleRegistration registration in previous.modules)
            {
                if (candidate.startedModules.Contains(registration.module))
                {
                    string id = registration.attribute.id;
                    candidate.moduleGraph.ReplaceDependencies(id, previous.moduleGraph.GetDependencies(id));
                }
            }

            foreach (PanelRegistration registration in candidate.panels)
            {
                if (existing.Contains(registration.panel) && previous.attachedPanels.Contains(registration.panel))
                {
                    candidate.attachedPanels.Add(registration.panel);
                }
            }
        }

        if (previous is not null)
        {
            DetachPrevious(previous, candidate, activation);
        }
        OrderModules(candidate);
        for (int i = 0; i < candidate.modules.Length; i++)
        {
            ModuleRegistration registration = candidate.modules[i];
            if (existing.Contains(registration.module) || candidate.startedModules.Contains(registration.module))
            {
                continue;
            }
            ActivateModule(candidate, registration);
        }
        OrderModules(candidate);

        var retainedPanelIDs = new HashSet<string>(
            candidate.panels
                .Where(registration => existing.Contains(registration.panel))
                .Select(static registration => registration.attribute.id),
            StringComparer.Ordinal
        );
        m_diagnostics.RetainPanels(retainedPanelIDs);
        for (int i = 0; i < candidate.panels.Length; i++)
        {
            PanelRegistration registration = candidate.panels[i];
            if (existing.Contains(registration.panel))
            {
                continue;
            }
            activation.attachedPanels.Add(registration);
            candidate.attachedPanels.Add(registration.panel);
            try
            {
                RunInGeneration(candidate, () => registration.panel.Attach(m_context));
                m_diagnostics.ResolvePanel(registration.attribute.id);
            }
            catch (Exception exception)
            {
                candidate.quarantinedPanels.Add(registration.panel);
                registration.panel.SetOpen(false);
                RunInGeneration(candidate, () => DetachPanel(registration, "failed activation cleanup"));
                candidate.attachedPanels.Remove(registration.panel);
                activation.attachedPanels.Remove(registration);
                m_diagnostics.ReportPanelFailure(registration.attribute.id, exception);
                LogError("Editor panel '{0}' failed to attach: {1}", registration.attribute.id, exception);
            }
        }

        m_diagnostics.Commit();
        RunInGeneration(candidate, () => m_state.Restore(GetAvailableState(candidate)));
        m_active = candidate;
    }

    /// <summary>
    /// Restores state retained for the previous snapshot after candidate activation fails.
    /// </summary>
    /// <param name="previous">
    /// The previous consumed by on activation rolled back; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="candidate">
    /// The candidate consumed by on activation rolled back; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    protected override void OnActivationRolledBack(
        Snapshot? previous,
        Snapshot candidate
    ) {
        ActivationState? activation = m_activation;
        m_active = previous;
        m_staging = null;
        if (activation is null || !ReferenceEquals(activation.candidate, candidate))
        {
            return;
        }
        List<Exception> failures = [];
        AttemptCleanup(activation.handlers.Rollback, failures);
        AttemptCleanup(m_interactions.RollbackGenerationTransition, failures);
        for (int i = activation.attachedPanels.Count - 1; i >= 0; i--)
        {
            PanelRegistration registration = activation.attachedPanels[i];
            AttemptCleanup(() => RunInGeneration(candidate, () => DetachPanel(registration, "activation rollback")), failures);
            candidate.attachedPanels.Remove(registration.panel);
        }

        for (int i = activation.startedModules.Count - 1; i >= 0; i--)
        {
            ModuleRegistration registration = activation.startedModules[i];
            AttemptCleanup(() => StopModule(candidate, registration, "activation rollback"), failures);
            candidate.startedModules.Remove(registration.module);
        }

        AttemptCleanup(() => RestorePrevious(activation), failures);
        m_activation = null;
        HashSet<string> previousPanelIDs = previous is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(
            GetAvailablePanels(previous).Select(static registration => registration.attribute.id),
            StringComparer.Ordinal
        );
        m_diagnostics.RetainPanels(previousPanelIDs);
        m_diagnostics.Commit();
        ThrowCleanupFailures(failures);
    }

    /// <summary>
    /// Releases previous-generation state after the candidate becomes active.
    /// </summary>
    /// <param name="previous">
    /// The previous consumed by on activation completed; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="currentSnapshot">
    /// The current snapshot consumed by on activation completed; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    protected override void OnActivationCompleted(
        Snapshot? previous,
        Snapshot currentSnapshot
    ) {
        ActivationState? activation = m_activation;
        if (activation is null || !ReferenceEquals(activation.candidate, currentSnapshot))
        {
            return;
        }
        activation.handlers.Complete();
        m_interactions.CompleteGenerationTransition();
        List<Exception> failures = [];
        if (previous is not null)
        {
            var retained = new HashSet<object>(currentSnapshot.instances, ReferenceEqualityComparer.Instance);
            for (int i = previous.modules.Length - 1; i >= 0; i--)
            {
                if (!retained.Contains(previous.modules[i].module) && previous.startedModules.Contains(previous.modules[i].module))
                {
                    ModuleRegistration item = previous.modules[i];
                    AttemptCleanup(() => StopModule(previous, item, "generation retirement"), failures);
                    previous.startedModules.Remove(previous.modules[i].module);
                }
            }
        }
        RetireDrawers(previous);
        NotifyExtensionsChanged();
        m_staging = null;
        m_activation = null;
        ThrowCleanupFailures(failures);
    }

    /// <summary>
    /// Releases the generation lease retained by an immutable registry snapshot.
    /// </summary>
    /// <param name="snapshot">
    /// The immutable state snapshot consumed by this operation.
    /// </param>
    protected override void DisposeSnapshot(Snapshot snapshot)
    {
        RetireDrawers(snapshot);
        HashSet<object>? retained = m_active is null ? null : new HashSet<object>(m_active.instances, ReferenceEqualityComparer.Instance);
        DisposeExtensions(snapshot.instances.Where(instance => retained?.Contains(instance) != true));
    }

    private void Deactivate(Snapshot snapshot)
    {
        m_interactions.RetireSceneViewports();
        RetireDrawers(snapshot);
        List<Exception> failures = [];
        for (int i = snapshot.panels.Length - 1; i >= 0; i--)
        {
            PanelRegistration registration = snapshot.panels[i];
            if (!snapshot.attachedPanels.Contains(registration.panel))
            {
                continue;
            }
            AttemptCleanup(() => RunInGeneration(snapshot, () => DetachPanel(registration, "shutdown")), failures);
            snapshot.attachedPanels.Remove(registration.panel);
        }

        for (int i = snapshot.modules.Length - 1; i >= 0; i--)
        {
            ModuleRegistration registration = snapshot.modules[i];
            if (!snapshot.startedModules.Contains(registration.module))
            {
                continue;
            }
            AttemptCleanup(() => StopModule(snapshot, registration, "shutdown"), failures);
            snapshot.startedModules.Remove(registration.module);
        }

        if (ReferenceEquals(m_active, snapshot))
        {
            m_active = null;
        }
        m_diagnostics.RetainPanels(new HashSet<string>(StringComparer.Ordinal));
        m_diagnostics.Commit();
        ThrowCleanupFailures(failures);
    }

    private void DetachPrevious(
        Snapshot previous,
        Snapshot next,
        ActivationState activation
    ) {
        var retained = new HashSet<object>(next.instances, ReferenceEqualityComparer.Instance);
        for (int i = previous.panels.Length - 1; i >= 0; i--)
        {
            PanelRegistration registration = previous.panels[i];
            if (retained.Contains(registration.panel) || !previous.attachedPanels.Contains(registration.panel))
            {
                continue;
            }
            activation.detachedPreviousPanels.Add(registration);
            RunInGeneration(previous, () => DetachPanel(registration, "generation retirement"));
            previous.attachedPanels.Remove(registration.panel);
        }
    }

    private void RestorePrevious(ActivationState activation)
    {
        Snapshot? previous = activation.previous;
        if (previous is null)
        {
            return;
        }
        List<Exception> failures = [];
        for (int i = activation.detachedPreviousPanels.Count - 1; i >= 0; i--)
        {
            PanelRegistration registration = activation.detachedPreviousPanels[i];
            try
            {
                previous.attachedPanels.Add(registration.panel);
                RunInGeneration(previous, () => registration.panel.Attach(m_context));
            }
            catch (Exception exception)
            {
                previous.quarantinedPanels.Add(registration.panel);
                failures.Add(exception);
                registration.panel.SetOpen(false);
                m_diagnostics.ReportPanelFailure(registration.attribute.id, exception);
                LogError("Editor panel '{0}' failed while restoring the previous generation: {1}", registration.attribute.id, exception);
            }
        }

        ThrowCleanupFailures(failures);
    }

    private void CapturePanelStates()
    {
        if (m_active is not null)
        {
            CapturePanelStates(m_active);
        }
    }

    private void CapturePanelStates(Snapshot snapshot)
    {
        foreach (PanelRegistration registration in snapshot.panels)
        {
            ReadOnlyMemory<byte> payload = registration.panel is IEditorPanelReloadState reloadable
                                           ? reloadable.CaptureReloadState().ToArray()
                                           : ReadOnlyMemory<byte>.Empty;
            m_panelStates[registration.attribute.id] = new PanelState(registration.panel.isOpen, payload);
        }
    }

    private void RunInGeneration(
        Snapshot snapshot,
        Action callback
    ) {
        Snapshot? previous = m_callbackGeneration;
        TypeCacheSnapshot? previousTypes = m_context.callbackTypes;
        m_callbackGeneration = snapshot;
        // The type catalog owns both snapshots during activation. Retained Editor views must not extend that lease.
        _ = snapshot.typeSnapshot.TryGetTarget(out TypeCacheSnapshot? callbackTypes);
        m_context.callbackTypes = callbackTypes;
        try
        {
            callback();
        }
        finally
        {
            m_callbackGeneration = previous;
            m_context.callbackTypes = previousTypes;
        }
    }

    private void ActivateModule(
        Snapshot snapshot,
        ModuleRegistration registration
    ) {
        foreach (string id in snapshot.moduleGraph.GetDependencies(registration.attribute.id))
        {
            ModuleRegistration required = snapshot.modules.Single(item => item.attribute.id == id);
            if (!snapshot.startedModules.Contains(required.module))
            {
                ActivateModule(snapshot, required);
            }
        }
        ActivationState? activation = m_activation is { } current && ReferenceEquals(current.candidate, snapshot)
                                      ? current
                                      : null;
        try
        {
            RunInGeneration(snapshot, () => m_state.RestoreModuleProperties(registration.attribute.id, registration.module));
            StartModule(snapshot, registration);
        }
        finally
        {
            // Completion order lets rollback stop dependents before the dependencies they started.
            activation?.startedModules.Add(registration);
        }
    }

    private void StartModule(
        Snapshot snapshot,
        ModuleRegistration registration
    ) {
        string? parent = snapshot.starting;
        snapshot.starting = registration.attribute.id;
        try
        {
            RunInGeneration(snapshot, () => registration.module.Start(m_context));
            CheckCycle(snapshot.moduleGraph);
        }
        finally
        {
            snapshot.starting = parent;
        }
        snapshot.startedModules.Add(registration.module);
    }

    private void StopModule(
        Snapshot snapshot,
        ModuleRegistration registration,
        string phase
    ) {
        try
        {
            RunInGeneration(
                snapshot,
                () => RetireResource($"module '{registration.attribute.id}' {phase}", () => registration.module.Stop(m_context))
            );
        }
        catch (Exception exception)
        {
            LogError("Editor module '{0}' failed during {1}: {2}", registration.attribute.id, phase, exception);
            ReportRetirementFailure(exception);
            throw;
        }
    }

    private void DetachPanel(
        PanelRegistration registration,
        string phase
    ) {
        try
        {
            RetireResource($"panel '{registration.attribute.id}' {phase}", () => registration.panel.Detach(m_context));
        }
        catch (Exception exception)
        {
            LogError("Editor panel '{0}' failed during {1}: {2}", registration.attribute.id, phase, exception);
            ReportRetirementFailure(exception);
            throw;
        }
    }

    private void ThrowCleanupFailures(List<Exception> failures)
    {
        if (failures.Count == 0)
        {
            return;
        }
        var failure = new AggregateException("Editor extension lifecycle cleanup failed.", failures);
        ReportRetirementFailure(failure);
        throw failure;
    }

    private void NotifyExtensionsChanged()
    {
        try
        {
            m_extensionsChanged();
        }
        catch (Exception exception)
        {
            LogError("Editor extension description invalidation failed: {0}", exception);
        }
    }

    private static DependencyGraph<string> CreateGraph(ModuleRegistration[] modules)
    {
        Dictionary<string, int> orders = modules.ToDictionary(
            item => item.attribute.id,
            item => item.attribute.order,
            StringComparer.Ordinal
        );
        Comparer<string> priority = Comparer<string>.Create((
            left,
            right
        ) =>
        {
            int result = orders[left].CompareTo(orders[right]);
            return result != 0 ? result : StringComparer.Ordinal.Compare(left, right);
        });
        var graph = new DependencyGraph<string>(StringComparer.Ordinal, priority);
        foreach (ModuleRegistration item in modules)
        {
            graph.AddNode(item.attribute.id);
            foreach (string id in item.attribute.dependencies)
            {
                if (!orders.ContainsKey(id))
                {
                    throw new InvalidOperationException($"Editor module '{item.attribute.id}' requires missing module '{id}'.");
                }
                graph.AddDependency(item.attribute.id, id);
            }
        }
        return graph;
    }

    private static void CheckCycle(DependencyGraph<string> graph)
    {
        if (graph.TryFindCycle(out IReadOnlyList<string> cycle))
        {
            throw new InvalidOperationException($"Editor module dependency cycle: {string.Join(" -> ", cycle)}.");
        }
    }

    private static void OrderModules(Snapshot snapshot)
    {
        CheckCycle(snapshot.moduleGraph);
        Dictionary<string, ModuleRegistration> registrations = snapshot.modules.ToDictionary(
            item => item.attribute.id,
            StringComparer.Ordinal
        );
        snapshot.modules = snapshot.moduleGraph.TopologicalSort().Select(id => registrations[id]).ToArray();
    }
}
