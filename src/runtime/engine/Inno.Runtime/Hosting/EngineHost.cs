using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

/// <summary>
/// Owns application-level engine services and creates isolated runtime sessions.
/// </summary>
public sealed class EngineHost : IDisposable
{
    private readonly object m_sync = new();
    private readonly HashSet<RuntimeSession> m_sessions = [];
    private IReadOnlyList<EngineModuleFactory> m_sharedFactories = [];
    private RuntimeModulePipeline? m_hostModules;
    private BackendLease? m_backendLease;
    private bool m_changingModules;
    private RetirementBarrier? m_retirement;
    private List<Exception>? m_retirementFailures;
    private bool m_disposed;
    private bool m_stopping;

    internal EngineHost(
        TimeSpan retirementTimeout,
        LogDeliveryMode logDeliveryMode,
        IAssemblyCatalogSource moduleSource,
        ITypeCatalogSource typeSource,
        ISerializationMetadataSource serializationMetadata
    ) {
        this.retirementTimeout = retirementTimeout;
        this.logs = new LogRouter(deliveryMode: logDeliveryMode);
        this.diagnostics = new DiagnosticHub();
        try
        {
            this.modules = new ModuleHost(new ModuleHostOptions
            {
                catalogSource = moduleSource,
                reportUnloadFailure = failure => diagnostics.Set(
                    new DiagnosticSource("inno.plugins.unload", "Plugin retirement"),
                    [new Diagnostic(
                        "plugin.assembly.unload",
                        $"Plugin assembly did not unload: {failure.Message}",
                        DiagnosticSeverity.Error
                    )]
                )
            });
            this.types = new TypeCatalog(modules, typeSource);
            this.serialization = new SerializationRegistry(types, serializationMetadata);
        }
        catch
        {
            serialization?.Dispose();
            types?.Dispose();
            modules?.Dispose();
            diagnostics.Dispose();
            logs.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the isolated logging router using this host's configured delivery policy.
    /// </summary>
    public LogRouter logs { get; }

    /// <summary>
    /// Gets the isolated diagnostic state hub owned by this host.
    /// </summary>
    public DiagnosticHub diagnostics { get; }

    /// <summary>
    /// Gets the shared admission gate for reload, recovery, Play, Build and Export.
    /// </summary>
    public GenerationCoordinator generations => modules.generations;

    /// <summary>
    /// Gets the isolated managed module host that owns this engine host's reload generations.
    /// </summary>
    public ModuleHost modules { get; private set; } = null!;

    /// <summary>
    /// Gets the isolated immutable type catalog derived from this host's active modules.
    /// </summary>
    public TypeCatalog types { get; private set; } = null!;

    /// <summary>
    /// Gets the isolated serialization registry derived from this host's active type generation.
    /// </summary>
    public SerializationRegistry serialization { get; private set; } = null!;

    /// <summary>
    /// Gets the application frame pipeline shared by every session. The engine starts it on first use
    /// or before the first session and disposes it after the last session. Callers borrow this pipeline.
    /// </summary>
    public RuntimeModulePipeline hostModules
    {
        get
        {
            lock (m_sync)
            {
                EnsureAdmission();
                return m_hostModules ?? StartHostModules([]);
            }
        }
    }

    /// <summary>
    /// Selects persistent application modules before the first session or device binding.
    /// </summary>
    /// <param name="factories">
    /// Fresh module constructors that remain available across device changes.
    /// </param>
    public void ConfigureHostModules(params EngineModuleFactory[] factories)
    {
        ArgumentNullException.ThrowIfNull(factories);
        lock (m_sync)
        {
            EnsureAdmission();
            if (m_hostModules is not null || m_sharedFactories.Count != 0)
            {
                throw new InvalidOperationException("Host modules have already been configured or started.");
            }
            m_sharedFactories = [.. factories];
        }
    }

    /// <summary>
    /// Creates an isolated Edit, Play, or Player runtime session.
    /// </summary>
    /// <param name="options">
    /// The validated ownership, storage, and timing options for the session.
    /// </param>
    /// <returns>
    /// A started session owned by this host and the caller.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="options"/> is null.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this host has been disposed.
    /// </exception>
    public RuntimeSession CreateSession(RuntimeSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_stopping)
            {
                throw new InvalidOperationException("The engine host is retiring and cannot acquire new owners.");
            }
            generations.EnsureReady("create a runtime session");
            RuntimeModulePipeline shared = hostModules;
            var session = new RuntimeSession(this, options);
            m_sessions.Add(session);
            try
            {
                session.Start(shared);
            }
            catch (Exception failure)
            {
                RetireFailedStartup(session, failure);
                throw;
            }
            return session;
        }
    }

    /// <summary>
    /// Binds application devices to the shared modules before startup or between frames.
    /// </summary>
    /// <param name="backends">
    /// Device-bound Host module factories and borrowed platform services. Only one binding can be active.
    /// </param>
    /// <returns>
    /// A lease that retires device-dependent modules before their devices are released.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Devices are already bound or the engine cannot change its modules.
    /// </exception>
    public IDisposable BindHostBackends(IReadOnlyList<object> backends)
    {
        ArgumentNullException.ThrowIfNull(backends);
        lock (m_sync)
        {
            EnsureAdmission();
            if (m_backendLease is not null)
            {
                throw new InvalidOperationException("This engine host already has a device binding.");
            }
            if (m_hostModules is null)
            {
                StartHostModules(backends);
            }
            else
            {
                ChangeBackends(backends);
            }
            return m_backendLease = new BackendLease(this);
        }
    }

    /// <summary>
    /// Disposes every owned session before releasing application metadata services.
    /// </summary>
    /// <exception cref="RetirementPendingException">
    /// Owned work is still draining, or a generation deadline failed. Dependencies remain owned.
    /// </exception>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        generations.EnsureRetirementSafe();
        try
        {
            // Metadata-only hosts are thread-neutral; attached modules enforce their own control thread.
            m_retirement ??= new RetirementBarrier("EngineHost", retirementTimeout);
            if (!m_retirement.TryComplete(DisposeCore))
            {
                throw new RetirementPendingException("EngineHost is still draining owned sessions or pipelines.");
            }
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is RetirementTimeoutException)
        {
            generations.Fault(failure);
            throw;
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception failure)
        {
            generations.Fault(failure);
            throw;
        }
    }

    internal TimeSpan retirementTimeout { get; }

    internal IEnumerable<RuntimeModuleInfo> DescribeHostModules() => m_hostModules?.Describe() ?? [];

    internal void Release(RuntimeSession session)
    {
        lock (m_sync)
        {
            m_sessions.Remove(session);
        }
    }

    private void EnsureAdmission()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_stopping || m_changingModules)
        {
            throw new InvalidOperationException("The engine cannot acquire modules during startup or retirement.");
        }
        generations.EnsureReady("acquire host modules");
    }

    private RuntimeModulePipeline StartHostModules(IReadOnlyList<object> backends)
    {
        var resources = new LifetimeScope();
        var context = new RuntimeContext(
            resources.Own(new EventDispatcher()),
            diagnostics,
            resources.Own(new IdentityAllocator()),
            types,
            resources
        );
        var pipeline = new RuntimeModulePipeline(context, retirementTimeout, generations, hostModules: null, m_sharedFactories);
        m_changingModules = true;
        m_hostModules = pipeline;
        try
        {
            pipeline.Start(backends);
            return pipeline;
        }
        catch (Exception failure)
        {
            RetireFailedStartup(pipeline, failure);
            m_hostModules = null;
            throw;
        }
        finally
        {
            m_changingModules = false;
        }
    }

    private void ChangeBackends(IReadOnlyList<object> backends)
    {
        m_changingModules = true;
        try
        {
            m_hostModules!.ChangeBackends(backends);
        }
        finally
        {
            m_changingModules = false;
        }
    }

    private void DisposeCore()
    {
        RuntimeSession[] sessions;
        lock (m_sync)
        {
            if (m_disposed)
            {
                return;
            }
            m_stopping = true;
            sessions = [.. m_sessions];
        }
        for (int index = sessions.Length - 1; index >= 0; index--)
        {
            try
            {
                sessions[index].DisposeFromHost();
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                (m_retirementFailures ??= []).Add(exception);
            }
        }
        if (m_hostModules is not null)
        {
            try
            {
                m_hostModules.Dispose();
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                (m_retirementFailures ??= []).Add(exception);
            }
        }
        m_sessions.Clear();
        m_sharedFactories = [];
        m_hostModules = null;
        m_backendLease = null;
        m_disposed = true;
        try
        {
            serialization.Dispose();
        }
        catch (Exception exception)
        {
            (m_retirementFailures ??= []).Add(exception);
        }
        try
        {
            types.Dispose();
        }
        catch (Exception exception)
        {
            (m_retirementFailures ??= []).Add(exception);
        }
        try
        {
            modules.Dispose();
        }
        catch (Exception exception)
        {
            (m_retirementFailures ??= []).Add(exception);
        }
        try
        {
            diagnostics.Dispose();
            logs.Dispose();
        }
        catch (Exception exception)
        {
            (m_retirementFailures ??= []).Add(exception);
        }
        if (m_retirementFailures is not null)
        {
            var failure = new AggregateException(
                "Engine host disposal encountered one or more failures.",
                m_retirementFailures
            );
            m_retirementFailures = null;
            throw failure;
        }
        generations.Wait();
    }

    private void RetireFailedStartup(
        IDisposable owner,
        Exception startupFailure
    ) {
        IDisposable? reservation = null;
        if (generations.state == GenerationState.Ready)
        {
            _ = generations.TryAcquireChange("retire failed runtime startup", out reservation);
        }
        using IDisposable? generationReservation = reservation;
        try
        {
            new RetirementBarrier("Failed runtime startup", retirementTimeout).Wait(owner.Dispose);
        }
        catch (Exception cleanupFailure)
        {
            var failure = new AggregateException("Runtime startup and retirement failed.", startupFailure, cleanupFailure);
            generations.Fault(failure);
            if (RetirementPendingException.Find(cleanupFailure) is not null)
            {
                throw;
            }
            throw failure;
        }
    }

    private sealed class BackendLease(EngineHost host) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            lock (host.m_sync)
            {
                if (host.m_backendLease != this) return;
                host.EnsureAdmission();
                host.ChangeBackends([]);
                host.m_backendLease = null;
            }
        }
    }
}
