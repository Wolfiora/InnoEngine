using System;
using System.Collections.Generic;
using Inno.Core.Execution;
using Inno.Scripting.Api;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Owns the state of one world and fixed simulation steps. Declare a stable ID with <see cref="RuntimeModuleAttribute"/>.
/// </summary>
/// <remarks>
/// Session modules require a public parameterless constructor. Resolve dependencies during OnStart and retain them
/// only through OnStop. The owner discards stopped instances and starts replacements with a new context.
/// Unsubscribe from events, stop background work and release resources acquired by the module in OnStop.
/// </remarks>
public abstract class RuntimeModule : IDisposable
{
    private readonly LifetimeScope m_lifetime = new();
    private readonly List<Exception> m_retirementFailures = [];
    private RuntimeContext? m_context;
    private IDisposable? m_frameScope;
    private bool m_started;
    private bool m_frameOpen;
    private bool m_disposed;
    private bool m_stopping;
    private bool m_stopCompleted;
    private int m_ownerThread;

    /// <summary>
    /// Gets whether this instance is attached to an owner and has not retired.
    /// </summary>
    public bool isStarted => m_started && !m_disposed && !m_stopping;

    /// <summary>
    /// Acquires module resources after every dependency has attached.
    /// </summary>
    /// <param name="context">
    /// The owner supplying infrastructure, content, backends and dependencies.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The module is already started.
    /// </exception>
    /// <remarks>
    /// The caller must own this instance before attachment. Failed attachment stops admission but leaves partial
    /// resources with that owner, which must drive Dispose through any pending retirement.
    /// </remarks>
    [ScriptingApiIgnore]
    public void Attach(RuntimeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_started)
        {
            throw new InvalidOperationException("A module cannot be attached to multiple owners.");
        }
        m_ownerThread = Environment.CurrentManagedThreadId;
        m_context = context;
        m_started = true;
        try
        {
            OnStart(this.context);
        }
        catch
        {
            // The enclosing owner was registered before Attach and retains this partial instance.
            m_stopping = true;
            throw;
        }
    }

    /// <summary>
    /// Begins one frame before event dispatch and simulation.
    /// </summary>
    /// <param name="frame">
    /// The immutable variable-frame state.
    /// </param>
    [ScriptingApiIgnore]
    public void BeginFrame(RuntimeFrame frame)
    {
        EnsureStarted();
        if (m_frameOpen)
        {
            throw new InvalidOperationException("A module frame is already open.");
        }
        m_frameOpen = true;
        try
        {
            OnBeginFrame(context.SetFrame(frame));
            m_frameScope = EnterFrameScope();
        }
        catch (Exception failure)
        {
            try
            {
                EndFrame(frame);
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Module frame entry and rollback failed.", failure, cleanup);
            }
            throw;
        }
    }

    /// <summary>
    /// Advances one deterministic simulation step.
    /// </summary>
    /// <param name="frame">
    /// The immutable fixed-step state.
    /// </param>
    [ScriptingApiIgnore]
    public void FixedUpdate(RuntimeFixedFrame frame)
    {
        EnsureFrame();
        OnFixedUpdate(context.SetFrame(frame));
    }

    /// <summary>
    /// Advances variable simulation state.
    /// </summary>
    /// <param name="frame">
    /// The immutable variable-frame state.
    /// </param>
    [ScriptingApiIgnore]
    public void Update(RuntimeFrame frame)
    {
        EnsureFrame();
        OnUpdate(context.SetFrame(frame));
    }

    /// <summary>
    /// Advances state that depends on completed variable simulation.
    /// </summary>
    /// <param name="frame">
    /// The immutable variable-frame state.
    /// </param>
    [ScriptingApiIgnore]
    public void LateUpdate(RuntimeFrame frame)
    {
        EnsureFrame();
        OnLateUpdate(context.SetFrame(frame));
    }

    /// <summary>
    /// Prepares frame output after simulation has completed.
    /// </summary>
    /// <param name="frame">
    /// The immutable variable-frame state.
    /// </param>
    [ScriptingApiIgnore]
    public void BeforeRender(RuntimeFrame frame)
    {
        EnsureFrame();
        OnPrepareOutput(context.SetFrame(frame));
    }

    /// <summary>
    /// Produces frame output owned by this module.
    /// </summary>
    /// <param name="frame">
    /// The immutable variable-frame state.
    /// </param>
    [ScriptingApiIgnore]
    public void Render(RuntimeFrame frame)
    {
        EnsureFrame();
        OnProduceOutput(context.SetFrame(frame));
    }

    /// <summary>
    /// Finalizes frame output even when rendering fails.
    /// </summary>
    /// <param name="frame">
    /// The immutable variable-frame state.
    /// </param>
    [ScriptingApiIgnore]
    public void AfterRender(RuntimeFrame frame)
    {
        EnsureFrame();
        OnCompleteOutput(context.SetFrame(frame));
    }

    /// <summary>
    /// Ends one frame and releases frame-scoped state.
    /// </summary>
    /// <param name="frame">
    /// The immutable variable-frame state.
    /// </param>
    [ScriptingApiIgnore]
    public void EndFrame(RuntimeFrame frame)
    {
        if (!m_frameOpen)
        {
            return;
        }
        EnsureThread();
        List<Exception> failures = [];
        TryRelease(() => OnEndFrame(context.SetFrame(frame)), failures);
        if (m_frameScope is { } scope)
        {
            m_frameScope = null;
            TryRelease(scope.Dispose, failures);
        }
        m_frameOpen = false;
        ThrowFailures(failures);
    }

    /// <summary>
    /// Releases attached module resources before dependencies detach.
    /// </summary>
    [ScriptingApiIgnore]
    public void Detach() => Dispose();

    /// <summary>
    /// Releases this owner's registrations and resources exactly once.
    /// </summary>
    /// <exception cref="RetirementPendingException">
    /// Tracked work, the stop hook or a child resource is still draining. Retry without releasing dependencies.
    /// </exception>
    /// <exception cref="AggregateException">
    /// Retirement failed after every cleanup stage was attempted.
    /// </exception>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        EnsureThread();
        m_stopping = true;
        TryRelease(() => EndFrame(default), m_retirementFailures);
        TryRetire(m_lifetime.Cancel);
        if (m_context is not null) TryRetire(m_context.resources.Cancel);
        if (!m_lifetime.isQuiescent || m_context?.resources.isQuiescent == false)
        {
            throw new RetirementPendingException(
                "Module retirement is pending: tracked work must finish before domain resources can be released."
            );
        }
        if (!m_stopCompleted && m_context is not null)
        {
            TryRetire(() => OnStop(context));
            m_stopCompleted = true;
        }
        TryRetire(m_lifetime.Dispose);
        if (m_context is not null) TryRetire(m_context.resources.Dispose);
        m_context = null;
        m_disposed = true;
        Exception[] failures = m_retirementFailures.ToArray();
        m_retirementFailures.Clear();
        if (failures.Length > 0)
        {
            throw new AggregateException("Module retirement failed after all cleanup stages were attempted.", failures);
        }
    }

    /// <summary>
    /// Gets resources and cancellation owned exclusively by this module.
    /// </summary>
    [ScriptingApiIgnore]
    protected LifetimeScope lifetime => m_lifetime;

    /// <summary>
    /// Gets the owning pipeline context during activation, frame callbacks and retirement.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// This instance has no pipeline owner.
    /// </exception>
    protected RuntimeContext context => m_context ?? throw new InvalidOperationException("This module has no pipeline owner.");

    /// <summary>
    /// Binds the engine service for the current frame after its snapshot has been captured.
    /// </summary>
    /// <returns>
    /// A binding to unwind after the end callback, or null for modules with no ambient service.
    /// </returns>
    [ScriptingApiIgnore]
    protected virtual IDisposable? EnterFrameScope() => null;

    /// <summary>
    /// Acquires this instance's resources on the owner thread after its dependencies have started.
    /// </summary>
    /// <param name="context">
    /// The active module owner.
    /// </param>
    /// <remarks>
    /// The owner calls this hook once before the first frame. Frame-scoped services become available during
    /// their frame callbacks. A failing activation retains its partial resources for the usual retirement path.
    /// </remarks>
    protected virtual void OnStart(RuntimeContext context) {}

    /// <summary>
    /// Captures snapshots and binds service façades.
    /// </summary>
    /// <param name="context">
    /// The variable frame timing.
    /// </param>
    protected virtual void OnBeginFrame(RuntimeContext context) {}

    /// <summary>
    /// Advances one deterministic fixed step.
    /// </summary>
    /// <param name="context">
    /// The fixed-step timing.
    /// </param>
    protected virtual void OnFixedUpdate(RuntimeContext context) {}

    /// <summary>
    /// Advances domain state on the variable clock.
    /// </summary>
    /// <param name="context">
    /// The variable frame timing.
    /// </param>
    protected virtual void OnUpdate(RuntimeContext context) {}

    /// <summary>
    /// Updates state that depends on completed simulation.
    /// </summary>
    /// <param name="context">
    /// The variable frame timing.
    /// </param>
    protected virtual void OnLateUpdate(RuntimeContext context) {}

    /// <summary>
    /// Opens resources required for this frame's output.
    /// </summary>
    /// <param name="context">
    /// The variable frame timing.
    /// </param>
    protected virtual void OnPrepareOutput(RuntimeContext context) {}

    /// <summary>
    /// Collects output commands without executing managed code on a native realtime callback.
    /// </summary>
    /// <param name="context">
    /// The variable frame timing.
    /// </param>
    protected virtual void OnProduceOutput(RuntimeContext context) {}

    /// <summary>
    /// Submits output and closes output-specific temporary resources.
    /// </summary>
    /// <param name="context">
    /// The variable frame timing.
    /// </param>
    protected virtual void OnCompleteOutput(RuntimeContext context) {}

    /// <summary>
    /// Finalizes control-thread frame state before execution bindings are revoked.
    /// </summary>
    /// <param name="context">
    /// The frame being closed.
    /// </param>
    protected virtual void OnEndFrame(RuntimeContext context) {}

    /// <summary>
    /// Release resources created by this instance, including any acquired during partial startup.
    /// Leave borrowed modules and services with their owners.
    /// </summary>
    /// <param name="context">
    /// The active module owner.
    /// </param>
    protected virtual void OnStop(RuntimeContext context) {}

    private void EnsureFrame()
    {
        EnsureStarted();
        if (!m_frameOpen)
        {
            throw new InvalidOperationException("No module frame is active.");
        }
    }

    private void EnsureStarted()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_stopping)
        {
            throw new InvalidOperationException("The module is retiring and cannot accept new work.");
        }
        EnsureThread();
        if (!m_started)
        {
            throw new InvalidOperationException("The module has not been attached.");
        }
    }

    private void EnsureThread()
    {
        if (m_ownerThread != 0 && m_ownerThread != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Module lifecycle operations require the owner thread.");
        }
    }

    private void TryRetire(Action release)
    {
        try
        {
            release();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            m_retirementFailures.Add(exception);
        }
    }

    private static void TryRelease(
        Action release,
        List<Exception> failures
    ) {
        try
        {
            release();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private static void ThrowFailures(List<Exception> failures)
    {
        if (failures.Count > 0)
        {
            throw new AggregateException("Module retirement failed after all cleanup stages were attempted.", failures);
        }
    }
}
