using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

/// <summary>
/// Hosts attribute-discovered editor extensions without depending on a presentation backend.
/// </summary>
public sealed class EditorInteractionRuntime : EditorRuntime
{
    private readonly Func<IDisposable>? m_enterExecution;
    private readonly EditorInteractions m_interactions;
    private readonly EditorExtensionCatalog m_catalog;
    private readonly IEditorShutdownParticipant[] m_shutdownParticipants;
    private readonly List<Exception> m_shutdownFailures = [];
    private EditorExtensionCatalog.Snapshot? m_describedSnapshot;
    private EditorPanelExtension[] m_panels = [];
    private EditorModalExtension[] m_modals = [];
    private bool m_started;
    private bool m_disposed;
    private bool m_stopping;
    private int m_shutdownStage;

    /// <summary>
    /// Creates an interaction runtime for an existing passive editor context.
    /// </summary>
    /// <param name="context">
    /// The passive editor context shared with the presentation backend.
    /// </param>
    /// <param name="types">
    /// The type catalog that owns editor extension generations.
    /// </param>
    /// <param name="logs">
    /// The host-owned logging router used by editor infrastructure.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> or <paramref name="logs"/> is <see langword="null"/>.
    /// </exception>
    public EditorInteractionRuntime(
        EditorContext context,
        TypeCatalog types,
        LogRouter logs
    ) : this(context, types, logs, []) {}

    /// <summary>
    /// Creates an interaction runtime for one project.
    /// </summary>
    /// <param name="projectDirectory">
    /// The project root containing Assets and Library.
    /// </param>
    /// <param name="types">
    /// The type catalog that owns editor extension generations.
    /// </param>
    /// <param name="logs">
    /// The host-owned logging router used by editor infrastructure.
    /// </param>
    /// <param name="keyboard">
    /// The explicit immutable product keyboard conventions.
    /// </param>
    public EditorInteractionRuntime(
        string projectDirectory,
        TypeCatalog types,
        LogRouter logs,
        EditorKeyboardPolicy keyboard
    ) : this(new EditorContext(projectDirectory, keyboard), types, logs) {}

    /// <summary>
    /// Creates an interaction runtime with stable host-owned extension services.
    /// </summary>
    /// <param name="context">
    /// The passive editor context shared with the presentation backend.
    /// </param>
    /// <param name="types">
    /// The type catalog that owns editor extension generations.
    /// </param>
    /// <param name="logs">
    /// The host-owned logging router used by editor infrastructure.
    /// </param>
    /// <param name="hostServices">
    /// Stable host-owned services that modules resolve through <see cref="EditorContext.services"/> and other
    /// editor extension constructors may request by assignable contract. Services
    /// implementing <see cref="IEditorShutdownParticipant"/> advance their own retirement after a client barrier.
    /// </param>
    /// <param name="enterExecution">
    /// Opens the owning product session for synchronous callbacks. Standalone catalogs may omit a session.
    /// </param>
    /// <param name="moduleIDs">
    /// Optional module IDs for a reduced host. Omit to discover all modules.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> or <paramref name="hostServices"/> is <see langword="null"/>.
    /// </exception>
    public EditorInteractionRuntime(
        EditorContext context,
        TypeCatalog types,
        LogRouter logs,
        IEnumerable<object> hostServices,
        Func<IDisposable>? enterExecution = null,
        IEnumerable<string>? moduleIDs = null
    ) : base(context)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentNullException.ThrowIfNull(hostServices);
        m_enterExecution = enterExecution;
        Logger logger = logs.CreateLogger<EditorInteractionRuntime>();
        TypeCacheSnapshot snapshot = types.current;
        var classifier = new AssemblyClassifier();
        IEnumerable<object> stores = snapshot.GetTypesImplementing<IEditorDocumentStore>()
            .Select(reference => reference.Resolve(snapshot))
            .Where(type => (
                !type.IsAbstract
                && !type.Assembly.IsCollectible
                && classifier.TryGetClassification(type.Assembly, out AssemblyDomain domain, out _)
                && domain == AssemblyDomain.InnoInternal
            ))
            .Select(snapshot.CreateInstance);
        object[] services = [..hostServices, ..stores];
        m_shutdownParticipants = services.OfType<IEditorShutdownParticipant>().ToArray();
        m_interactions = new EditorInteractions(
            context,
            services.OfType<IdentityAllocator>(),
            logger,
            services.OfType<SerializationRegistry>().SingleOrDefault(),
            services.OfType<DiagnosticHub>().SingleOrDefault(),
            enterExecution
        );
        m_catalog = new EditorExtensionCatalog(
            types,
            context,
            m_interactions,
            logger,
            new object[] { logs }.Concat(services),
            InvalidateDescriptions,
            moduleIDs
        );
        m_interactions.Attach(m_catalog);
        AttachModuleLookup(m_catalog);
        context.serviceLookup = m_catalog.services;
        context.interactionHost = m_interactions;
    }

    /// <summary>
    /// Gets the active presentation-independent interaction entry point.
    /// </summary>
    public IEditorInteractionHost interactions => m_interactions;

    /// <summary>
    /// Gets active dockable panel extensions in deterministic order.
    /// </summary>
    public IReadOnlyList<EditorPanelExtension> panels
    {
        get
        {
            RefreshDescriptions();
            return m_panels;
        }
    }

    /// <summary>
    /// Gets active modal extensions in deterministic order.
    /// </summary>
    public IReadOnlyList<EditorModalExtension> modals
    {
        get
        {
            RefreshDescriptions();
            return m_modals;
        }
    }

    /// <summary>
    /// Gets the number of active dockable panels.
    /// </summary>
    public int panelCount => panels.Count;

    /// <summary>
    /// Starts value processing after validating the current state.
    /// </summary>
    public override void Start()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_stopping)
        {
            throw new InvalidOperationException("A retiring editor runtime cannot restart.");
        }
        if (m_started)
        {
            return;
        }
        using IDisposable? scope = m_enterExecution?.Invoke();
        _ = m_catalog.extensions;
        m_catalog.AttachAuthoring();
        m_started = true;
    }

    /// <summary>
    /// Recomputes owned state from the current validated inputs.
    /// </summary>
    /// <param name="frame">
    /// The frame consumed by update; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public override void Update(EditorFrame frame)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_stopping)
        {
            throw new InvalidOperationException("A retiring editor runtime cannot update.");
        }
        if (!m_started)
        {
            Start();
        }
        using IDisposable? scope = m_enterExecution?.Invoke();
        SetFrame(frame);
        m_interactions.Update();
        m_catalog.UpdatePanelVisibility();
        m_catalog.UpdateModules();
    }

    /// <summary>
    /// Runs a synchronous presentation callback in this runtime's execution scope between frames.
    /// </summary>
    /// <param name="callback">
    /// The presentation work to complete before returning to the native dispatcher.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The callback is null.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The runtime has been disposed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The runtime is retiring.
    /// </exception>
    public void RunPresentationCallback(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_stopping)
        {
            throw new InvalidOperationException("A retiring editor runtime cannot run presentation callbacks.");
        }
        using IDisposable? scope = m_enterExecution?.Invoke();
        callback();
    }

    /// <summary>
    /// Flushes queued actions and visibility lifecycle callbacks after the presentation traversal has completed.
    /// </summary>
    public void Flush()
    {
        using IDisposable? scope = m_enterExecution?.Invoke();
        m_interactions.Update();
        m_catalog.UpdatePanelVisibility();
    }

    /// <summary>
    /// Captures every stateful active module and panel and atomically flushes changed project state
    /// to disk.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this runtime has been disposed.
    /// </exception>
    public void SaveState()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        using IDisposable? scope = m_enterExecution?.Invoke();
        m_catalog.SaveState();
    }

    /// <summary>
    /// Freezes automatic extension-state persistence and writes the final state before modules
    /// begin shutting down.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this runtime has been disposed.
    /// </exception>
    /// <remarks>
    /// This operation is idempotent. After it succeeds, later disposal cannot recapture transient
    /// teardown state such as an empty scene workspace.
    /// </remarks>
    public void PrepareShutdown()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        using IDisposable? scope = m_enterExecution?.Invoke();
        RetireActionClients();
        m_catalog.PrepareShutdown();
    }

    /// <summary>
    /// Dispatches an unhandled keyboard event through contextual shortcuts.
    /// </summary>
    /// <param name="keyEvent">
    /// The keyboard event received from the application event stream.
    /// </param>
    public void HandleKeyPressed(KeyPressedEvent keyEvent)
    {
        ArgumentNullException.ThrowIfNull(keyEvent);
        using IDisposable? scope = m_enterExecution?.Invoke();
        if (m_interactions.DispatchShortcut(keyEvent))
        {
            keyEvent.HandleInGlobal();
        }
    }

    /// <summary>
    /// Releases the resources owned by this implementation.
    /// </summary>
    /// <exception cref="AggregateException">
    /// Thrown after all shutdown stages have been attempted when one or more stages failed.
    /// </exception>
    /// <exception cref="RetirementPendingException">
    /// A stage still owns live work. This runtime retains all remaining stages and rejects new updates.
    /// </exception>
    public override void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        using IDisposable? scope = m_enterExecution?.Invoke();
        if (!m_stopping)
        {
            m_stopping = true;
        }
        while (m_shutdownStage < 5)
        {
            switch (m_shutdownStage)
            {
                case 0:
                    TryShutdownStage(RetireActionClients, m_shutdownFailures);
                    break;
                case 1:
                    TryShutdownStage(m_catalog.PrepareShutdown, m_shutdownFailures);
                    break;
                case 2:
                    TryShutdownStage(() => m_catalog.Shutdown(saveState: false), m_shutdownFailures);
                    break;
                case 3:
                    TryShutdownStage(m_interactions.Shutdown, m_shutdownFailures);
                    break;
                case 4:
                    TryShutdownStage(m_catalog.Dispose, m_shutdownFailures);
                    break;
            }
            m_shutdownStage++;
        }
        m_disposed = true;
        DetachModuleLookup(m_catalog);
        if (ReferenceEquals(context.serviceLookup, m_catalog.services))
        {
            context.serviceLookup = null;
        }
        context.interactionHost = null;
        m_panels = [];
        m_modals = [];
        m_describedSnapshot = null;
        GC.SuppressFinalize(this);
        if (m_shutdownFailures.Count != 0)
        {
            var failure = new AggregateException(
                "One or more editor interaction shutdown stages failed.",
                m_shutdownFailures
            );
            m_shutdownFailures.Clear();
            throw failure;
        }
    }

    private void RefreshDescriptions()
    {
        EditorExtensionCatalog.Snapshot snapshot = m_catalog.extensions;
        if (ReferenceEquals(snapshot, m_describedSnapshot))
        {
            return;
        }

        var panels = new List<EditorPanelExtension>(snapshot.panels.Length);
        for (int i = 0; i < snapshot.panels.Length; i++)
        {
            EditorExtensionCatalog.PanelRegistration registration = snapshot.panels[i];
            if (snapshot.quarantinedPanels.Contains(registration.panel))
            {
                continue;
            }
            panels.Add(
                new EditorPanelExtension(
                    registration.attribute.id,
                    registration.attribute.title,
                    registration.attribute.order,
                    registration.iconID,
                    registration.panel,
                    () => m_catalog.TakePanelFocusRequest(registration.attribute.id),
                    exception => m_catalog.QuarantinePanel(snapshot, registration, exception)
                )
            );
        }
        m_panels = panels.ToArray();

        var modals = new List<EditorModalExtension>(snapshot.modals.Length);
        for (int i = 0; i < snapshot.modals.Length; i++)
        {
            EditorExtensionCatalog.ModalRegistration registration = snapshot.modals[i];
            if (snapshot.quarantinedModals.Contains(registration.modal))
            {
                continue;
            }
            modals.Add(
                new EditorModalExtension(
                    registration.attribute.id,
                    registration.attribute.title,
                    registration.attribute.order,
                    registration.modal,
                    exception => m_catalog.QuarantineModal(snapshot, registration, exception)
                )
            );
        }
        m_modals = modals.ToArray();
        m_describedSnapshot = snapshot;
    }

    private void InvalidateDescriptions()
    {
        m_panels = [];
        m_modals = [];
        m_describedSnapshot = null;
    }

    private void RetireActionClients()
    {
        try
        {
            m_interactions.RetireActionClients();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            foreach (IEditorShutdownParticipant participant in m_shutdownParticipants)
            {
                participant.OnRetirementPending(pendingRetirement);
            }
            throw;
        }
    }

    private static void TryShutdownStage(
        Action stage,
        ICollection<Exception> failures
    ) {
        try
        {
            stage();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }
}
