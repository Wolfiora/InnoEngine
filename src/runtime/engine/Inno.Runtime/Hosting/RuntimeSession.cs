using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Inno.Assets;
using Inno.Core.Coroutines;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Jobs;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.References;
using Inno.Runtime.Contracts;
using Inno.Scene;

namespace Inno.Runtime;

/// <summary>
/// Owns all mutable simulation, identity, asset, scheduling, and logging state for one isolated execution session.
/// </summary>
public sealed partial class RuntimeSession : IDisposable
{
    private readonly ProjectSettingsExecutionContext m_settingsContext = new();

    private readonly AssetExecutionContext m_assetExecutionContext = new();
    private readonly LogSessionContext m_logContext = new();
    private readonly CancellationTokenSource m_bindingLifetime = new();
    private readonly EngineHost m_host;
    private readonly IdentityAllocator m_identities;
    private readonly CoroutineScheduler m_coroutines = new();
    private readonly SessionCoroutineRegistry m_coroutineGenerations;
    private readonly RuntimeClock m_clock = new();
    private readonly RuntimeRandom m_random;
    private readonly RetirementBarrier m_retirement;
    private JobScheduler m_jobs = null!;
    private RuntimeModulePipeline? m_modules;
    private SerializationGeneration? m_serialization;
    private SessionLogSink? m_sessionLog;
    private AssetDatabase? m_assets;
    private ProjectSettingsStore? m_ownedSettings;
    private IAssetReferenceResolver? m_snapshotAssets;
    private ReferenceCatalog m_references = ReferenceCatalog.empty;
    private List<Exception>? m_retirementFailures;
    private float m_fixedAccumulator;
    private RuntimeScenePreparation? m_scenePreparation;
    private bool m_hasTicked;
    private bool m_disposed;

    internal RuntimeSession(
        EngineHost host,
        RuntimeSessionOptions options
    ) {
        m_host = host;
        this.options = Validate(options);
        this.sessionID = LogSessionID.Create();
        m_random = new RuntimeRandom(
            this.options.randomSeed ?? System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MinValue, int.MaxValue)
        );
        m_identities = new IdentityAllocator();
        m_coroutineGenerations = new SessionCoroutineRegistry(host.types, this, m_coroutines);
        this.events = new EventDispatcher();
        m_retirement = new RetirementBarrier($"Runtime session {sessionID}", host.retirementTimeout);
    }

    /// <summary>
    /// Gets the validated immutable options used to create this session.
    /// </summary>
    public RuntimeSessionOptions options { get; private set; }

    /// <summary>
    /// Gets the seed actually used by this session's <see cref="Random"/> stream.
    /// </summary>
    public int randomSeed => m_random.seed;

    /// <summary>
    /// Gets the unique logging identity assigned to this session.
    /// </summary>
    public LogSessionID sessionID { get; }

    /// <summary>
    /// Gets the event dispatcher owned by this session.
    /// </summary>
    public EventDispatcher events { get; }

    /// <summary>
    /// Gets the identity domain that owns every live object in this isolated session.
    /// </summary>
    public IdentityAllocator identities => m_identities;

    /// <summary>
    /// Gets the immutable cross-domain reference resolver generation owned by this session.
    /// </summary>
    public ReferenceCatalog references => m_references;

    /// <summary>
    /// Gets the dependency-ordered module generation owned by this session.
    /// </summary>
    public RuntimeModulePipeline modules
        => m_modules ?? throw new InvalidOperationException("Runtime modules are not initialized.");

    /// <summary>
    /// Gets or sets the finite non-negative simulation time multiplier.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the assigned value is negative, NaN, or infinite.
    /// </exception>
    public float timeScale
    {
        get => m_clock.timeScale;
        set => m_clock.SetTimeScale(value);
    }

    /// <summary>
    /// Gets or sets whether scaled simulation is paused while unscaled modules continue to receive frames.
    /// </summary>
    public bool isPaused
    {
        get => m_clock.isPaused;
        set => m_clock.SetPaused(value);
    }

    /// <summary>
    /// Gets the isolated scene world owned by this session.
    /// </summary>
    public SceneWorld scenes { get; private set; } = null!;

    /// <summary>
    /// Gets the source-free runtime asset database configured for this session.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when this Edit or Play session was composed without a runtime content deployment.
    /// </exception>
    public AssetDatabase assets
        => m_assets ?? throw new InvalidOperationException(
            "This runtime session was created without a deployed asset database."
        );

    /// <summary>
    /// Captures external modules and publicly visible built-ins in this session on the owner thread.
    /// </summary>
    /// <returns>
    /// Detached module and service descriptions for inspection.
    /// </returns>
    public IReadOnlyList<RuntimeModuleInfo> DescribeModules() => modules.Describe();

    /// <summary>
    /// Binds this session's script façades to the current asynchronous execution context.
    /// </summary>
    /// <returns>
    /// A strict last-in-first-out scope owned by the caller.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this session has been disposed.
    /// </exception>
    public IDisposable EnterExecutionScope()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        var scopes = new List<IDisposable>(11);
        try
        {
            scopes.Add(ExecutionBindingManager.instance.EnterSession(m_bindingLifetime.Token));
            scopes.Add(m_host.logs.EnterScope());
            scopes.Add(m_host.diagnostics.EnterScope());
            scopes.Add(m_logContext.Enter(sessionID));
            scopes.Add(scenes.EnterScope());
            scopes.Add(m_clock.EnterScope());
            scopes.Add(ExecutionBindingManager.instance.Enter<BindingKey, RuntimeSession>(this, threadAffine: true));
            scopes.Add(ExecutionBindingManager.instance.Enter<CoroutineBindingKey, RuntimeSession>(this, threadAffine: true));
            scopes.Add(ExecutionBindingManager.instance.Enter<SnapshotBindingKey, RuntimeSession>(this, threadAffine: true));
            if (((IAssetLookup?)m_assets ?? options.assetLookup) is { } assets)
            {
                scopes.Add(m_assetExecutionContext.EnterScope(assets));
            }
            if ((m_ownedSettings ?? options.projectSettings) is { } settings)
            {
                scopes.Add(m_settingsContext.EnterScope(settings));
            }
            return new ExecutionScope(scopes);
        }
        catch
        {
            for (int index = scopes.Count - 1; index >= 0; index--)
            {
                scopes[index].Dispose();
            }
            throw;
        }
    }

    /// <summary>
    /// Advances session events, jobs, coroutines, and scene lifecycle by one frame.
    /// </summary>
    /// <param name="deltaTime">
    /// The elapsed frame time in seconds; negative values are treated as zero.
    /// </param>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this session has been disposed.
    /// </exception>
    /// <exception cref="RetirementPendingException">
    /// A faulted generation still owns live dependencies and cannot execute another frame.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Scene preparation still owns this session.
    /// </exception>
    public void Tick(float deltaTime)
    {
        m_host.generations.EnsureRetirementSafe();
        using IDisposable scope = EnterExecutionScope();
        if (m_scenePreparation is not null)
        {
            throw new InvalidOperationException("Release scene preparation before advancing the runtime session.");
        }
        m_hasTicked = true;
        float delta = Math.Clamp(deltaTime, 0f, options.maxFrameDeltaTime);
        RuntimeFrame frame = m_clock.Update(delta);
        m_jobs.BeginFrame();
        bool moduleFrameActive = false;
        try
        {
            _ = m_assets?.CompletePendingLoads();
            moduleFrameActive = true;
            modules.BeginFrame(frame);
            events.Flush();
            m_coroutines.Tick(frame.deltaTime);
            if (options.kind != RuntimeSessionKind.Edit && !frame.isPaused)
            {
                m_fixedAccumulator += frame.deltaTime;
                int steps = 0;
                while (m_fixedAccumulator >= options.fixedDeltaTime
                       && steps < options.maxFixedStepsPerFrame
                ) {
                    RuntimeFixedFrame fixedFrame = m_clock.BeginFixedStep(options.fixedDeltaTime);
                    modules.FixedUpdate(fixedFrame);
                    m_fixedAccumulator -= options.fixedDeltaTime;
                    steps++;
                }
                if (steps == options.maxFixedStepsPerFrame
                    && m_fixedAccumulator >= options.fixedDeltaTime
                ) {
                    m_fixedAccumulator = 0f;
                }
            }
            modules.Update(frame);
            modules.LateUpdate(frame);
            modules.RenderFrame(frame);
        }
        finally
        {
            try
            {
                if (moduleFrameActive)
                {
                    modules.EndFrame(frame);
                }
            }
            finally
            {
                try
                {
                    m_jobs.EndFrame();
                }
                finally
                {
                    m_jobs.DrainMainThreadQueue();
                }
            }
        }
    }

    /// <summary>
    /// Stops every coroutine owned by a runtime object before that object is retired by an atomic reload.
    /// </summary>
    /// <param name="owner">
    /// The exact owner identity supplied when its coroutines were started.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="owner"/> is null.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this session has been disposed.
    /// </exception>
    public void StopCoroutines(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_coroutines.StopAllCoroutines(owner);
    }

    /// <summary>
    /// Releases scene, asset, scheduling, serialization, and logging ownership for this session.
    /// </summary>
    /// <exception cref="RetirementPendingException">
    /// Session work has not drained or a shared generation still owns live dependencies.
    /// </exception>
    public void Dispose()
    {
        try
        {
            Retire();
        }
        finally
        {
            if (m_disposed)
            {
                m_host.Release(this);
            }
        }
    }

    internal static RuntimeSession current => ExecutionBindingManager.instance.Resolve<BindingKey, RuntimeSession>();

    internal RuntimeRandom random => m_random;

    internal CoroutineHandle StartCoroutine(
        object owner,
        IEnumerator routine
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(routine);

        m_coroutineGenerations.EnsureRegistered();
        return m_coroutines.StartCoroutine(owner, routine);
    }

    internal bool StopCoroutine(CoroutineHandle handle) => m_coroutines.StopCoroutine(handle);

    internal void Start()
    {
        m_jobs = new JobScheduler(
            options.jobExecutionMode switch
            {
                RuntimeJobExecutionMode.SingleThread => JobExecutionMode.SingleThread,
                RuntimeJobExecutionMode.WorkerPool => JobExecutionMode.WorkerPool,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(options),
                    options.jobExecutionMode,
                    "Unknown runtime job execution mode."
                )
            },
            new JobSchedulerOptions
            {
                workerCount = options.jobWorkerCount,
                inlineBatchThreshold = 1
            }
        );
        scenes = new SceneWorld(m_identities, m_host.types);
        if (options.createLogSink is not null)
        {
            ILogSink sink = options.createLogSink(sessionID)
                            ?? throw new InvalidOperationException("The session log factory returned no sink.");
            m_sessionLog = new SessionLogSink(sessionID, sink);
            m_host.logs.RegisterSink(m_sessionLog);
        }
        if (options.contentStore is not null)
        {
            m_serialization = m_host.serialization.CaptureGeneration();
            m_assets = new AssetDatabase(
                options.contentStore,
                m_serialization,
                m_host.types.current,
                m_identities,
                options.assetResidencyBudgetBytes,
                options.assetPreparationBudgetBytes
            );
        }
        if (options.createProjectSettings is { } createProjectSettings)
        {
            m_ownedSettings = createProjectSettings(this)
                              ?? throw new InvalidOperationException("The project settings factory returned no store.");
        }
        if (options.kind != RuntimeSessionKind.Edit && options.fixedInterval is null
            && (m_ownedSettings ?? options.projectSettings) is { } settings
        ) {
            GameTimeSettings timing = settings.Get<GameTimeSettings>(GameTimeSettings.settingID);
            options = options with
            {
                fixedDeltaTime = 1f / timing.fixedFrameRate,
                maxFrameDeltaTime = Math.Max(options.maxFrameDeltaTime, 1f / timing.targetFrameRate),
                maxFixedStepsPerFrame = Math.Max(options.maxFixedStepsPerFrame, (timing.fixedFrameRate - 1) / timing.targetFrameRate + 1)
            };
        }
        using IDisposable scope = EnterExecutionScope();
        IReferenceResolver[] referenceResolvers = m_assets is IReferenceResolver assetResolver
                                                  ? [.. options.referenceResolvers, assetResolver]
                                                  : [.. options.referenceResolvers];
        IAssetReferenceResolver? prefabAssets = m_assets
                                                ?? options.referenceResolvers.OfType<IAssetReferenceResolver>().SingleOrDefault();
        m_snapshotAssets = prefabAssets;
        if (prefabAssets is not null)
        {
            scenes.ConfigurePrefabInstantiation(m_host.serialization, prefabAssets);
        }
        m_references = referenceResolvers.Length == 0
                       ? ReferenceCatalog.empty
                       : ReferenceCatalog.Create(1, referenceResolvers);
        var context = new RuntimeContext(
            events,
            m_host.diagnostics,
            m_identities,
            m_host.types,
            new LifetimeScope(),
            options.kind == RuntimeSessionKind.Edit
        );
        m_modules = new RuntimeModulePipeline(context, m_host.retirementTimeout, m_host.generations);
        m_modules.Start(
            [RuntimeModuleFactory.For<SceneModule>(), scenes, .. options.createServices(this)],
            options.discoverModules
        );
    }

    internal void DisposeFromHost() => Retire();

    private void Retire()
    {
        if (m_disposed)
        {
            return;
        }
        m_host.generations.EnsureRetirementSafe();
        try
        {
            if (!m_retirement.TryComplete(DisposeCore))
            {
                throw new RetirementPendingException($"Runtime session {sessionID} is still draining owned work.");
            }
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is RetirementTimeoutException)
        {
            m_host.generations.Fault(failure);
            throw;
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception failure)
        {
            m_host.generations.Fault(failure);
            throw;
        }
    }

    private void DisposeCore()
    {
        if (m_disposed)
        {
            return;
        }
        try
        {
            using IDisposable? scope = scenes is null ? null : EnterExecutionScope();
            using IDisposable snapshotAdmission = ExecutionBindingManager.instance.Suspend<SnapshotBindingKey, RuntimeSession>();
            m_playSnapshots = [];
            m_playLayouts = [];
            m_scenePreparation?.Dispose();
            using (ExecutionBindingManager.instance.Suspend<CoroutineBindingKey, RuntimeSession>())
            {
                DisposeStage(m_coroutineGenerations, ref m_retirementFailures);
                DisposeStage(m_coroutines, ref m_retirementFailures);
            }
            if (m_modules is not null)
            {
                DisposeStage(m_modules, ref m_retirementFailures);
            }
            if (m_assets is not null)
            {
                DisposeStage(m_assets, ref m_retirementFailures);
            }
            if (scenes is not null)
            {
                DisposeStage(scenes, ref m_retirementFailures);
            }
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            m_jobs?.DrainMainThreadQueue();
            throw;
        }
        catch (Exception exception)
        {
            (m_retirementFailures ??= []).Add(exception);
        }
        m_disposed = true;
        m_bindingLifetime.Cancel();
        m_bindingLifetime.Dispose();
        m_snapshotAssets = null;
        if (m_ownedSettings is not null)
        {
            DisposeStage(m_ownedSettings, ref m_retirementFailures);
            m_ownedSettings = null;
        }
        if (m_jobs is not null)
        {
            DisposeStage(m_jobs, ref m_retirementFailures);
        }
        if (m_serialization is not null)
        {
            DisposeStage(m_serialization, ref m_retirementFailures);
        }
        DisposeStage(events, ref m_retirementFailures);
        DisposeStage(m_identities, ref m_retirementFailures);
        if (m_sessionLog is not null)
        {
            m_host.logs.UnregisterSink(m_sessionLog);
            DisposeStage(m_sessionLog, ref m_retirementFailures);
        }
        if (m_retirementFailures is not null)
        {
            var failure = new AggregateException(
                "Runtime session disposal encountered one or more failures.",
                m_retirementFailures
            );
            m_retirementFailures = null;
            throw failure;
        }
    }

    private static RuntimeSessionOptions Validate(RuntimeSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.applicationID);
        if (options.projectSettings is not null && options.createProjectSettings is not null)
        {
            throw new ArgumentException("Project settings cannot be both borrowed and session-owned.", nameof(options));
        }
        if (!float.IsFinite(options.fixedDeltaTime) || options.fixedDeltaTime <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Fixed delta time must be positive.");
        }
        if (options.assetResidencyBudgetBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Asset residency budget cannot be negative.");
        }
        if (options.assetPreparationBudgetBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Asset preparation budget must be positive.");
        }
        if (!float.IsFinite(options.maxFrameDeltaTime) || options.maxFrameDeltaTime <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Maximum frame delta time must be positive.");
        }
        if (options.maxFixedStepsPerFrame <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Maximum fixed steps must be positive.");
        }
        if (options.kind == RuntimeSessionKind.Player && options.contentStore is null)
        {
            throw new ArgumentException("A Player session requires an immutable content store.", nameof(options));
        }
        return new RuntimeSessionOptions
        {
            kind = options.kind,
            applicationID = options.applicationID,
            contentStore = options.contentStore,
            assetLookup = options.assetLookup,
            projectSettings = options.projectSettings,
            createProjectSettings = options.createProjectSettings,
            createLogSink = options.createLogSink,
            assetResidencyBudgetBytes = options.assetResidencyBudgetBytes,
            assetPreparationBudgetBytes = options.assetPreparationBudgetBytes,
            fixedInterval = options.fixedInterval,
            maxFrameDeltaTime = options.maxFrameDeltaTime,
            maxFixedStepsPerFrame = options.maxFixedStepsPerFrame,
            jobExecutionMode = options.jobExecutionMode,
            jobWorkerCount = options.jobWorkerCount,
            randomSeed = options.randomSeed,
            discoverModules = options.discoverModules,
            createServices = options.createServices
                             ?? throw new ArgumentException("Runtime service provider cannot be null.", nameof(options)),
            referenceResolvers = options.referenceResolvers?.ToArray()
                                 ?? throw new ArgumentException("Runtime reference resolvers cannot be null.", nameof(options))
        };
    }

    private static void DisposeStage(
        IDisposable stage,
        ref List<Exception>? failures
    ) {
        try
        {
            stage.Dispose();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures ??= [];
            failures.Add(exception);
        }
    }

    private sealed class ExecutionScope(IReadOnlyList<IDisposable> scopes) : IDisposable
    {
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
            for (int index = scopes.Count - 1; index >= 0; index--)
            {
                scopes[index].Dispose();
            }
            m_disposed = true;
        }
    }

    internal sealed class CoroutineBindingKey;

    internal sealed class SnapshotBindingKey;

    private sealed class BindingKey;
}
