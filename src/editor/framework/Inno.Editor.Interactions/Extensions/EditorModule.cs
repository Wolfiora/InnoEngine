using System;
using System.Collections.Generic;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns optional shared state and lifecycle for one editor feature.
/// Simple panels and actions do not need a module.
/// </summary>
/// <remarks>
/// Declare a public parameterless constructor. Cache services and dependencies from OnStart only until OnStop.
/// Host event subscriptions made during OnStart retire on failed startup or completed stop.
/// The host discards stopped instances.
/// Persistent <see cref="SerializablePropertyAttribute"/> members are restored before startup.
/// The editor saves them under the module's declared ID in the project.
/// </remarks>
public abstract class EditorModule : IDisposable, ISerializable
{
    private readonly List<Exception> m_retirementFailures = [];
    private LifetimeScope? m_subscriptions;
    private bool m_started;
    private bool m_disposed;
    private bool m_active;
    private EditorContext? m_context;

    /// <summary>
    /// Gets whether modules ordered after this module must defer their updates for the current frame.
    /// </summary>
    /// <remarks>
    /// A module may return <see langword="true"/> while completing a project-wide bootstrap or atomic
    /// transition that later modules must not observe partially. Panels and modals remain drawable.
    /// </remarks>
    public virtual bool blocksFollowingUpdates => false;

    /// <summary>
    /// Starts the module after the containing extension generation becomes active.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the active runtime.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the module has been disposed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the module is already started.
    /// </exception>
    [ScriptingApiIgnore]
    public void Start(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_started)
        {
            throw new InvalidOperationException($"Editor module '{GetType().FullName}' is already started.");
        }
        m_context = context;
        m_started = true;
        m_subscriptions = new LifetimeScope();
        try
        {
            using IDisposable binding = m_subscriptions.EnterObserverScope();
            InvokeCallback(context, OnStart);
            m_active = true;
        }
        catch
        {
            m_subscriptions.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Updates the module once per editor frame before panels and modals are drawn.
    /// </summary>
    /// <param name="context">
    /// The shared editor context containing the current frame state.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the module has been disposed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the module is not started.
    /// </exception>
    [ScriptingApiIgnore]
    public void Update(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!m_active)
        {
            throw new InvalidOperationException($"Editor module '{GetType().FullName}' is not started.");
        }
        InvokeCallback(context, OnUpdate);
    }

    /// <summary>
    /// Stops the module before the containing extension generation is released.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the runtime being stopped.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the module has been disposed.
    /// </exception>
    /// <exception cref="RetirementPendingException">
    /// Live work still depends on this module. Its owner must retain it and retry Stop before disposal.
    /// </exception>
    /// <remarks>
    /// Also compensates a partially failed Start. Completed stops are idempotent; pending stops may be retried.
    /// </remarks>
    [ScriptingApiIgnore]
    public void Stop(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!m_started)
        {
            return;
        }
        m_active = false;
        try
        {
            InvokeCallback(context, OnStop);
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch
        {
            CompleteStop(context);
            throw;
        }
        CompleteStop(context);
    }

    void IDisposable.Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        if (m_context is not null)
        {
            try
            {
                Stop(m_context);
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
        try
        {
            OnDispose();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            m_retirementFailures.Add(exception);
        }
        m_disposed = true;
        GC.SuppressFinalize(this);
        if (m_retirementFailures.Count > 0)
        {
            var failure = new AggregateException("Editor module retirement failed.", m_retirementFailures);
            m_retirementFailures.Clear();
            throw failure;
        }
    }

    /// <summary>
    /// Reacts after persistent configuration is restored, edited, undone, or redone.
    /// </summary>
    /// <param name="context">
    /// The current editor context. The module's updated properties are already available.
    /// </param>
    protected virtual void OnConfigurationChanged(EditorContext context) {}

    /// <summary>
    /// Registers a resource for reverse-order release when startup fails or this instance stops.
    /// </summary>
    /// <typeparam name="T">
    /// The disposable resource type.
    /// </typeparam>
    /// <param name="resource">
    /// The resource whose ownership transfers to this module.
    /// </param>
    /// <returns>
    /// The registered resource.
    /// </returns>
    protected T Own<T>(T resource)
        where T : IDisposable => (m_subscriptions ?? throw new InvalidOperationException("No active editor module.")).Own(resource);

    /// <summary>
    /// Runs after the module generation becomes active and before its first update.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the active runtime.
    /// </param>
    protected virtual void OnStart(EditorContext context) {}

    /// <summary>
    /// Runs once per editor frame before views are drawn.
    /// </summary>
    /// <param name="context">
    /// The shared editor context containing the current frame state.
    /// </param>
    protected virtual void OnUpdate(EditorContext context) {}

    /// <summary>
    /// Runs before the module generation is released and its disposable instances are destroyed.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the runtime being stopped.
    /// </param>
    /// <remarks>
    /// This includes partial startup compensation. Pending retirement must throw RetirementPendingException
    /// and preserve unfinished ownership; completed steps must be idempotent across retries.
    /// </remarks>
    protected virtual void OnStop(EditorContext context) {}

    /// <summary>
    /// Captures readable project state owned by this module.
    /// </summary>
    /// <param name="state">
    /// The writable parameter that receives the complete readable state for this module.
    /// </param>
    /// <remarks>
    /// Override this method for manual state in addition to persistent serialized members.
    /// </remarks>
    [ScriptingApiIgnore]
    protected virtual void Capture(EditorState state) {}

    /// <summary>
    /// Restores readable project state owned by this module.
    /// </summary>
    /// <param name="state">
    /// The read-only state parameter for this module. Missing or incompatible values return the
    /// fallback supplied to <see cref="EditorState.Get{T}(string, T)"/>.
    /// </param>
    /// <remarks>
    /// This method is called only when <see cref="Capture"/> is overridden. It runs once after the
    /// module is started and before the module is allowed to capture replacement state.
    /// </remarks>
    [ScriptingApiIgnore]
    protected virtual void Restore(EditorState state) {}

    /// <summary>
    /// Releases resources owned by this module after it has stopped and left the active extension
    /// generation.
    /// </summary>
    protected virtual void OnDispose() {}

    internal void ConfigurationChanged(EditorContext context) => InvokeCallback(context, OnConfigurationChanged);

    private void CompleteStop(EditorContext context)
    {
        m_subscriptions?.Dispose();
        m_subscriptions = null;
        m_started = false;
        m_context = null;
        context.NotifyModuleStopped(this);
    }

    private void InvokeCallback(
        EditorContext context,
        Action<EditorContext> callback
    ) {
        EditorModule? previous = context.callbackModule;
        context.callbackModule = this;
        try
        {
            callback(context);
        }
        finally
        {
            context.callbackModule = previous;
        }
    }
}
