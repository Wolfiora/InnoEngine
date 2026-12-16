using System;
using System.Numerics;
using System.Runtime.ExceptionServices;
using Inno.Core.Execution;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Base class for editor panel implementations.
/// </summary>
public abstract class EditorPanel
{
    private bool m_attached;
    private bool m_ready;
    private bool m_opened;
    private bool m_closing;

    /// <summary>
    /// Gets whether the presentation backend should inset this panel body by its standard
    /// window padding.
    /// </summary>
    public virtual bool useWindowPadding => true;

    /// <summary>
    /// Gets whether the presentation backend may create a scroll range for this panel window.
    /// </summary>
    /// <remarks>
    /// Full-canvas panels should return <see langword="false"/> and manage navigation inside their
    /// own content instead of allowing the host window to scroll.
    /// </remarks>
    public virtual bool allowScrolling => true;

    /// <summary>
    /// Gets the initial floating size in UI coordinates; zero leaves native auto-sizing in control. Saved layouts take precedence.
    /// </summary>
    public virtual Vector2 initialSize => Vector2.Zero;

    /// <summary>
    /// Gets whether the owner has requested this panel to be visible.
    /// </summary>
    public bool isOpen { get; private set; } = true;

    /// <summary>
    /// Gets whether visibility-scoped resources are still retiring. The panel cannot reopen until they retire.
    /// </summary>
    public bool isClosing => m_closing;

    /// <summary>
    /// Records the host's requested visibility without invoking plugin callbacks during action dispatch.
    /// </summary>
    /// <param name="open">
    /// Whether to open the panel at the next lifecycle boundary.
    /// </param>
    /// <exception cref="RetirementPendingException">
    /// A previous open interval has not finished closing.
    /// </exception>
    /// <remarks>
    /// Called on the Editor owner thread. Authors request visibility through Editor actions.
    /// Initial restored visibility can be assigned before attachment. A close request immediately prevents drawing.
    /// </remarks>
    [ScriptingApiIgnore]
    public void SetOpen(bool open)
    {
        if (open && m_closing)
        {
            throw new RetirementPendingException("The panel's previous open interval is still retiring.");
        }
        isOpen = open;
        if (!open && m_opened) m_closing = true;
    }

    /// <summary>
    /// Applies requested visibility on the owner thread outside action dispatch and presentation traversal.
    /// </summary>
    /// <param name="context">
    /// The borrowed context whose services remain available during callbacks.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The context is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The panel has not completed attachment.
    /// </exception>
    /// <exception cref="RetirementPendingException">
    /// Closing work has not drained; retain the panel and retry.
    /// </exception>
    /// <remarks>
    /// Opening and refresh failures schedule close compensation. Non-pending callback failures propagate to the extension owner.
    /// </remarks>
    [ScriptingApiIgnore]
    public void UpdateVisibility(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!m_ready) throw new InvalidOperationException("The panel has not completed attachment.");
        if (m_closing) Close(context);
        if (!isOpen || modeUnavailableReason is not null) return;
        try
        {
            if (m_opened)
            {
                RefreshVisibleContent(context);
            }
            else
            {
                m_opened = true;
                OnOpen(context);
            }
        }
        catch
        {
            isOpen = false;
            m_closing = true;
            throw;
        }
    }

    /// <summary>
    /// Attaches the panel after its extension generation becomes active.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the active runtime.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the panel is already attached.
    /// </exception>
    [ScriptingApiIgnore]
    public void Attach(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (m_attached)
        {
            throw new InvalidOperationException($"Editor panel '{GetType().FullName}' is already attached.");
        }
        m_attached = true;
        OnAttach(context);
        m_ready = true;
    }

    /// <summary>
    /// Detaches the panel before its extension generation is released.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the runtime being detached.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="RetirementPendingException">
    /// Panel work is still active. The owner must retain the panel and its dependencies and retry detachment.
    /// </exception>
    /// <remarks>
    /// Also compensates partial attachment. Completed detachment is idempotent; a pending panel cannot draw.
    /// </remarks>
    [ScriptingApiIgnore]
    public void Detach(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!m_attached)
        {
            return;
        }
        m_ready = false;
        // Keep visibility resources and generation dependencies alive while close work drains.
        Exception? closeFailure = null;
        try
        {
            Close(context);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            closeFailure = exception;
        }
        try
        {
            OnDetach(context);
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            if (closeFailure is not null) throw new AggregateException(closeFailure, pendingRetirement);
            throw;
        }
        catch (Exception detachFailure)
        {
            m_attached = false;
            if (closeFailure is not null) throw new AggregateException(closeFailure, detachFailure);
            throw;
        }
        m_attached = false;
        if (closeFailure is not null) ExceptionDispatchInfo.Capture(closeFailure).Throw();
    }

    /// <summary>
    /// Draws the complete dockable contents of the panel for the current frame.
    /// </summary>
    /// <param name="context">
    /// The shared editor context containing current selection, focus, and frame state.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="context"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the panel is not attached.
    /// </exception>
    [ScriptingApiIgnore]
    public void Draw(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!m_ready)
        {
            throw new InvalidOperationException($"Editor panel '{GetType().FullName}' is not attached.");
        }
        if (isOpen && m_opened && !m_closing && modeUnavailableReason is null) OnDraw(context);
    }

    internal string? modeUnavailableReason { get; private set; }

    /// <summary>
    /// Draws the complete dockable contents of this panel for the current frame.
    /// </summary>
    /// <param name="context">
    /// The shared editor context containing current selection, focus, and frame state.
    /// </param>
    protected abstract void OnDraw(EditorContext context);

    /// <summary>
    /// Runs after the panel is attached to an active extension generation.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the active runtime.
    /// </param>
    protected virtual void OnAttach(EditorContext context) {}

    /// <summary>
    /// Acquires resources for one visible interval after attachment and state restoration.
    /// </summary>
    /// <param name="context">
    /// The borrowed owner-thread Editor context.
    /// </param>
    /// <remarks>
    /// Create panel-owned action clients and previews here. Opening again starts a new interval.
    /// If this callback fails, OnClose compensates partially acquired resources before detachment.
    /// </remarks>
    protected virtual void OnOpen(EditorContext context) {}

    /// <summary>
    /// Releases visible-interval resources after a close request or before generation detachment.
    /// </summary>
    /// <param name="context">
    /// The borrowed owner-thread context; scene and feature services are still available.
    /// </param>
    /// <remarks>
    /// Dispose panel-owned previews and action clients here. Throw RetirementPendingException when work has not
    /// drained, retaining unfinished resources for the next attempt. Do not repeat completed cleanup steps.
    /// This also compensates partial OnOpen failure and never depends on another rendered frame.
    /// </remarks>
    protected virtual void OnClose(EditorContext context) {}

    /// <summary>
    /// Runs before the panel is detached from its active extension generation.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the runtime being detached.
    /// </param>
    /// <remarks>
    /// This includes failed attachment compensation. Retain unfinished resources when throwing
    /// RetirementPendingException and avoid repeating completed cleanup steps on the next attempt.
    /// </remarks>
    protected virtual void OnDetach(EditorContext context) {}

    /// <summary>
    /// Captures readable project state owned by this panel.
    /// </summary>
    /// <param name="state">
    /// The writable parameter that receives the complete readable state for this panel.
    /// </param>
    /// <remarks>
    /// Overriding this method opts the panel into project-state IO. Panels that keep the base
    /// implementation are never registered with the persistence coordinator and therefore perform
    /// no state reads or writes. Panel visibility is persisted separately for every registered panel.
    /// </remarks>
    protected virtual void Capture(EditorState state) {}

    /// <summary>
    /// Restores readable project state owned by this panel.
    /// </summary>
    /// <param name="state">
    /// The read-only state parameter for this panel. Missing or incompatible values return the
    /// fallback supplied to <see cref="EditorState.Get{T}(string, T)"/>.
    /// </param>
    /// <remarks>
    /// This method is called only when <see cref="Capture"/> is overridden. It runs once after the
    /// panel is attached and before the panel is allowed to capture replacement state.
    /// </remarks>
    protected virtual void Restore(EditorState state) {}

    internal void SetModeAvailability(string? unavailableReason)
    {
        modeUnavailableReason = unavailableReason;
        if (unavailableReason is not null && m_opened)
        {
            m_closing = true;
        }
    }

    internal virtual void RefreshVisibleContent(EditorContext context) {}

    private void Close(EditorContext context)
    {
        if (!m_opened) return;
        m_closing = true;
        try
        {
            OnClose(context);
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            throw;
        }
        catch
        {
            m_opened = false;
            m_closing = false;
            throw;
        }
        m_opened = false;
        m_closing = false;
    }
}
