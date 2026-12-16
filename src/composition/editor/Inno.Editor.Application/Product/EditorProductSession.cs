using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Audio;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Project;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;
using Inno.UI.Runtime;

namespace Inno.Editor.Application;

/// <summary>
/// Owns the common engine, project, and Edit session lifecycle shared by Editor products.
/// </summary>
public sealed class EditorProductSession : IDisposable
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly ScriptWorkerBudget m_workerBudget = new();
    private readonly LifetimeScope m_resources;
    private readonly int m_ownerThread;
    private readonly EngineHost m_engine;
    private readonly RuntimeSession m_session;
    private readonly IEditorAudioHost? m_audio;
    private readonly Queue<Action> m_frameBoundary;
    private readonly object[] m_productServices;
    private bool m_interactionRuntimeCreated;
    private bool m_retiring;
    private bool m_disposed;

    private EditorProductSession(
        EditorHostOptions options,
        LifetimeScope resources,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(options.keyboard);
        ArgumentNullException.ThrowIfNull(options.createEngineHost);
        ArgumentNullException.ThrowIfNull(options.createModules);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.dotnetHost);
        cancellationToken.ThrowIfCancellationRequested();
        EngineHost engine = resources.Own(options.createEngineHost());
        EditorProject project = resources.Own(
            EditorProject.Open(
                options.projectDirectory,
                engine,
                options.dotnetHost,
                options.presentationCompiler,
                m_workerBudget,
                options.createPlayContentCompiler,
                cancellationToken
            )
        );
        ScopedAssetLookup authoringAssets = project.assets.ForScope(AssetDeploymentScope.AuthoringOnly);
        using IDisposable assetsScope = new AssetExecutionContext().EnterScope(authoringAssets);
        using IDisposable settingsScope = project.settings.EnterExecutionScope();
        var frameBoundary = new Queue<Action>();
        EditorReloadCoordinator reloads = options.deferReloadsToFrameBoundary
                                          ? new EditorReloadCoordinator(frameBoundary.Enqueue)
                                          : new EditorReloadCoordinator();
        ScriptExecutionSupervisor? execution = null;
        if (options.executionWorker is { } worker)
        {
            ArgumentNullException.ThrowIfNull(worker.createStartInfo);
            execution = new ScriptExecutionSupervisor(
                worker.productBuildID,
                () => worker.createStartInfo(project.projectDirectory),
                m_workerBudget,
                worker.receivePresentation is { } receive
                ? (
                    identity,
                    process,
                    metadata
                ) => receive(identity.sessionID, identity.generation, process, metadata)
                : null,
                worker.retirePresentation is { } retire
                ? identity => retire(identity.sessionID, identity.generation)
                : null
            );
            _ = resources.Own(new ExecutionRetirement(execution));
        }
        IReadOnlyList<object> productServices = options.composeServices?.Invoke(
            new EditorProjectComposition
            {
                engine = engine,
                project = project,
                reloads = reloads,
                execution = execution,
                workerBudget = m_workerBudget,
                resources = resources
            }
        ) ?? [];
        if (execution is not null && productServices.OfType<ScriptAuthoringSession>().SingleOrDefault() is { } authoring
            && authoring.workerBudget != m_workerBudget
        ) {
            throw new InvalidOperationException("Authoring must use the Editor project's shared worker budget.");
        }
        IEditorAudioHost? audio = productServices.OfType<IEditorAudioHost>().SingleOrDefault();
        var defaultSessionOptions = new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Edit,
            applicationID = "inno.editor",
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createModules = options.createModules,
            createBackends = options.createBackends,
            assetLookup = authoringAssets,
            projectSettings = project.settings,
            referenceResolvers = [project.assets]
        };
        RuntimeSessionOptions sessionOptions = options.configureEditSession(defaultSessionOptions);
        sessionOptions = sessionOptions with
        {
            kind = RuntimeSessionKind.Edit,
            applicationID = "inno.editor",
            createModules = options.createModules,
            createBackends = options.createBackends,
            assetLookup = authoringAssets,
            projectSettings = project.settings,
            referenceResolvers = [project.assets]
        };
        RuntimeSession session = resources.Own(engine.CreateSession(sessionOptions));
        var context = new EditorContext(project.projectDirectory, options.keyboard, options.initialLayoutDocument);
        cancellationToken.ThrowIfCancellationRequested();
        m_resources = resources;
        m_engine = engine;
        this.project = project;
        m_session = session;
        m_audio = audio;
        this.context = context;
        this.reloads = reloads;
        this.execution = execution;
        m_frameBoundary = frameBoundary;
        m_productServices = [.. productServices];
        m_ownerThread = Environment.CurrentManagedThreadId;
    }

    /// <summary>
    /// Gets the engine services borrowed by this product until retirement.
    /// </summary>
    public EngineHost engine => m_engine;

    /// <summary>
    /// Gets the project services borrowed by this product until retirement.
    /// </summary>
    public EditorProject project { get; }

    /// <summary>
    /// Gets the shared editor context used by this product's extension runtime.
    /// </summary>
    public EditorContext context { get; }

    /// <summary>
    /// Gets the project reload coordinator shared by product extensions.
    /// </summary>
    public EditorReloadCoordinator reloads { get; }

    /// <summary>
    /// Gets the private script execution supervisor owned by this product session when available.
    /// </summary>
    public ScriptExecutionSupervisor? execution { get; }

    /// <summary>
    /// Gets the active scene world owned by the Edit runtime.
    /// </summary>
    public SceneWorld scenes => m_session.scenes;

    /// <summary>
    /// Gets the identity resolver owned by the Edit runtime.
    /// </summary>
    public IdentityAllocator identities => m_session.identities;

    /// <summary>
    /// Creates the product's presentation-independent extension runtime with host-owned presentation services.
    /// </summary>
    /// <param name="presentationServices">
    /// The services owned by the presentation host and available to discovered extensions.
    /// </param>
    /// <param name="moduleIDs">
    /// Optional module IDs for a reduced host. Omit to discover all modules.
    /// </param>
    /// <returns>
    /// The interaction runtime. The caller owns it and must dispose it before this product session.
    /// </returns>
    public EditorInteractionRuntime CreateInteractionRuntime(
        IEnumerable<object> presentationServices,
        IEnumerable<string>? moduleIDs = null
    ) {
        ArgumentNullException.ThrowIfNull(presentationServices);
        EnsureOwner();
        EnsureActive();
        if (m_interactionRuntimeCreated)
        {
            throw new InvalidOperationException("An editor product session can create only one interaction runtime.");
        }
        using IDisposable scope = EnterExecutionScope();
        List<object> services =
        [
            m_engine,
            m_engine.modules,
            m_engine.diagnostics,
            m_engine.types,
            m_engine.serialization,
            m_assetSerializationContext.Create(project.assets.ForScope(AssetDeploymentScope.AuthoringOnly)),
            m_session,
            scenes,
            identities,
            project.assets,
            project.identities,
            project.plugins,
            project.compiler,
            project.settings,
            reloads
        ];
        if (m_productServices.OfType<ScriptAuthoringSession>().SingleOrDefault() is null)
        {
            services.Add(m_resources.Own(new ScriptAuthoringSession(project.projectDirectory, null, m_workerBudget)));
        }
        if (execution is not null)
        {
            services.Add(execution);
        }
        foreach (object service in m_productServices)
        {
            services.Add(service);
        }
        foreach (object service in presentationServices)
        {
            ArgumentNullException.ThrowIfNull(service);
            services.Add(service);
        }
        var runtime = new EditorInteractionRuntime(context, m_engine.types, m_engine.logs, services, EnterExecutionScope, moduleIDs);
        m_interactionRuntimeCreated = true;
        return runtime;
    }

    /// <summary>
    /// Advances project reconciliation and the owned Edit session on its owner thread.
    /// </summary>
    /// <param name="deltaTime">
    /// A finite non-negative elapsed interval in seconds.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The interval is negative or non-finite.
    /// </exception>
    public void Update(float deltaTime)
    {
        EnsureOwner();
        EnsureActive();
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        using (EnterExecutionScope())
        {
            project.Update(allowPluginRefresh: reloads.CanActivateReload(out _));
        }
        EnsureActive();
        m_session.Tick(deltaTime);
    }

    /// <summary>
    /// Enqueues an event for the product-owned Edit session.
    /// </summary>
    /// <param name="evnt">
    /// The event to dispatch on the next session tick.
    /// </param>
    public void EnqueueEvent(Event evnt)
    {
        ArgumentNullException.ThrowIfNull(evnt);
        EnsureOwner();
        EnsureActive();
        m_session.events.Enqueue(evnt);
    }

    /// <summary>
    /// Creates an event hub in the product-owned Edit session.
    /// </summary>
    /// <returns>
    /// A hub retired with the returned hub's owner.
    /// </returns>
    public EventHub CreateEventHub()
    {
        EnsureOwner();
        EnsureActive();
        return m_session.events.CreateHub();
    }

    /// <summary>
    /// Subscribes an observer to completed event dispatch for this product.
    /// </summary>
    /// <param name="observer">
    /// The observer invoked synchronously on the dispatching thread.
    /// </param>
    /// <returns>
    /// A subscription that removes the observer when disposed.
    /// </returns>
    public IDisposable SubscribeEvents(Action<Event> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        EnsureOwner();
        EnsureActive();
        m_session.events.dispatched += observer;
        return new EventSubscription(m_session, observer);
    }

    /// <summary>
    /// Enters the execution scope of the product-owned Edit session.
    /// </summary>
    /// <returns>
    /// A scope that restores the prior execution context when disposed.
    /// </returns>
    public IDisposable EnterExecutionScope()
    {
        EnsureOwner();
        EnsureActive();
        return m_session.EnterExecutionScope();
    }

    /// <summary>
    /// Enters the product-composed audio host's scope for the Edit session.
    /// </summary>
    /// <returns>
    /// A scope that restores the prior audio and session execution contexts.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// This product did not compose an audio host.
    /// </exception>
    public IDisposable EnterAudioExecutionScope()
    {
        EnsureOwner();
        EnsureActive();
        IEditorAudioHost audio = m_audio
                                 ?? throw new InvalidOperationException("This editor product does not provide an audio execution owner.");
        return audio.EnterExecutionScope(m_session);
    }

    /// <summary>
    /// Enters the UI execution scope of the product-owned Edit session.
    /// </summary>
    /// <returns>
    /// A scope that restores the prior UI execution context when disposed.
    /// </returns>
    public IDisposable EnterUIExecutionScope()
    {
        EnsureOwner();
        EnsureActive();
        return m_session.modules.Get<UIRuntime>().EnterExecutionScope();
    }

    /// <summary>
    /// Runs queued product-frame work after the current frame has completed.
    /// </summary>
    public void DrainFrameBoundary()
    {
        EnsureOwner();
        EnsureActive();
        if (m_frameBoundary.Count == 0)
        {
            return;
        }
        using IDisposable scope = EnterExecutionScope();
        while (m_frameBoundary.Count > 0)
        {
            EnsureActive();
            m_frameBoundary.Dequeue()();
        }
    }

    /// <summary>
    /// Retires the product session and all common services it owns.
    /// </summary>
    public void Dispose()
    {
        EnsureOwner();
        if (m_disposed)
        {
            return;
        }
        m_retiring = true;
        m_resources.Dispose();
        m_disposed = true;
    }

    /// <summary>
    /// Opens the common engine, project, and Edit session lifetime for a product.
    /// </summary>
    /// <param name="options">
    /// Product-selected engine, session, script, and service composition.
    /// </param>
    /// <param name="resources">
    /// Empty dedicated scope that remains caller-owned until construction succeeds. Ownership then transfers to
    /// the returned product; when startup fails, the caller retains the scope and must retire it.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels startup before ownership is transferred to the returned session.
    /// </param>
    /// <returns>
    /// The active session that now owns the supplied lifetime scope.
    /// </returns>
    /// <exception cref="TimeoutException">
    /// The project is already owned by another editor.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Startup was canceled.
    /// </exception>
    public static EditorProductSession Open(
        EditorHostOptions options,
        LifetimeScope resources,
        CancellationToken cancellationToken = default
    ) => new(options, resources, cancellationToken);

    private void EnsureActive() => ObjectDisposedException.ThrowIf(m_retiring || m_disposed, this);

    private void EnsureOwner()
    {
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Editor product session operations must run on its owning thread.");
        }
    }

    private sealed class ExecutionRetirement(ScriptExecutionSupervisor supervisor) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            try
            {
                supervisor.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch (Exception failure)
            {
                throw new RetirementPendingException("The Editor could not confirm retirement of its script execution workers.", failure);
            }
        }
    }

    private sealed class EventSubscription(
        RuntimeSession session,
        Action<Event> observer
    ) : IDisposable
    {
        private bool m_disposed;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (m_disposed)
            {
                return;
            }
            session.events.dispatched -= observer;
            m_disposed = true;
        }
    }
}
