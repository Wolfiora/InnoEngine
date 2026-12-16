using System;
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
/// Unsubscribe from events, stop background work and release resources acquired by the module in OnStop.
/// The host discards stopped instances.
/// Persistent <see cref="SerializablePropertyAttribute"/> members are restored before startup.
/// The editor saves them under the module's declared ID in the project.
/// </remarks>
public abstract class EditorModule : IDisposable, ISerializable
{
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
        InvokeCallback(context, OnStart);
        m_active = true;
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
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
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
            Stop(m_context);
        }
        m_disposed = true;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Reacts after persistent configuration is restored, edited, undone, or redone.
    /// </summary>
    /// <param name="context">
    /// The current editor context. The module's updated properties are already available.
    /// </param>
    protected virtual void OnConfigurationChanged(EditorContext context) {}

    /// <summary>
    /// Runs after the module generation becomes active and before its first update.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the active runtime.
    /// </param>
    protected virtual void OnStart(EditorContext context) {}

    /// <summary>
    /// Receives each editor update. Project modules run asynchronously in their authoring worker.
    /// A backlogged worker can receive a combined elapsed interval.
    /// </summary>
    /// <param name="context">
    /// The shared editor context containing the current frame state.
    /// </param>
    protected virtual void OnUpdate(EditorContext context) {}

    /// <summary>
    /// Release resources acquired by this module, including those from partial startup.
    /// Leave borrowed modules and services with their owners.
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

    internal void ConfigurationChanged(EditorContext context) => InvokeCallback(context, OnConfigurationChanged);

    private void CompleteStop(EditorContext context)
    {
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
