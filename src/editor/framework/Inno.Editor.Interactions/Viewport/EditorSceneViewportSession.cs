using System;
using Inno.Core.Input;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns one Scene viewport's mode, tool, logical pointer capture and gesture lifecycle.
/// </summary>
public sealed class EditorSceneViewportSession : IDisposable
{
    private readonly IEditorInteractionHost m_host;
    private readonly string m_viewportID;
    private readonly Inno.Core.Execution.CollectibleObservers<Action> m_interactionCancelledObservers = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action> m_modeRetiredObservers = new();
    private EditorSceneModeContext? m_context;
    private IEditorSceneModeSession? m_mode;
    private IEditorSceneToolSession? m_tool;
    private int? m_pointer;
    private MouseButton? m_button;
    private bool m_toolOwnsPointer;
    private bool m_cancelPending;
    private bool m_disposed;

    /// <summary>
    /// Creates a viewport session using the active Editor workspace.
    /// </summary>
    /// <param name="viewportID">
    /// Stable identity of this viewport, distinct from other open viewports.
    /// </param>
    /// <param name="host">
    /// The workspace supplying shared actions and selection.
    /// </param>
    public EditorSceneViewportSession(
        string viewportID,
        IEditorInteractionHost host
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        ArgumentNullException.ThrowIfNull(host);
        m_viewportID = viewportID;
        m_host = host;
    }

    /// <summary>
    /// Gets the ID the presentation must retain native capture for, or null.
    /// </summary>
    public int? capturedPointerID => m_pointer;

    /// <summary>
    /// Gets whether a mode is available to this viewport.
    /// </summary>
    public bool hasMode => m_mode is not null;

    /// <summary>
    /// Notifies the presentation after transient input was cancelled.
    /// </summary>
    public event Action? interactionCancelled
    {
        add => m_interactionCancelledObservers.Add(value);
        remove => m_interactionCancelledObservers.Remove(value);
    }

    /// <summary>
    /// Notifies the presentation after the current mode and its resources retire.
    /// </summary>
    public event Action? modeRetired
    {
        add => m_modeRetiredObservers.Add(value);
        remove => m_modeRetiredObservers.Remove(value);
    }

    /// <summary>
    /// Replaces the active mode and retires any tool owned by the previous mode.
    /// </summary>
    /// <param name="mode">
    /// The new mode, or null while the viewport has no active mode.
    /// </param>
    /// <param name="reason">
    /// The transition that retired the preceding sessions.
    /// </param>
    public void SetMode(
        IEditorSceneMode? mode,
        EditorSceneCancelReason reason = EditorSceneCancelReason.ModeChanged
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        Retire(reason);
        if (mode is not null)
        {
            var context = new EditorSceneModeContext(m_viewportID, m_host);
            m_mode = mode.Open(context);
            m_context = context;
            m_cancelPending = true;
        }
    }

    /// <summary>
    /// Switches the current mode's active tool after cancelling input.
    /// </summary>
    /// <param name="tool">
    /// The selected applicable tool, or null.
    /// </param>
    public void SetTool(IEditorSceneTool? tool)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_mode is null)
        {
            throw new InvalidOperationException("A Scene tool requires an open mode.");
        }
        Cancel(EditorSceneCancelReason.ToolChanged);
        IEditorSceneToolSession? previous = m_tool;
        m_tool = null;
        previous?.Dispose();
        m_tool = tool?.Open(new EditorSceneToolContext(m_context!));
        m_cancelPending = true;
    }

    /// <summary>
    /// Gets the active mode's plan with the active tool's overlay, when present.
    /// </summary>
    /// <param name="sample">
    /// The current viewport frame.
    /// </param>
    /// <returns>
    /// The plan, or null when there is no active mode.
    /// </returns>
    public EditorSceneViewPlan? DescribeView(EditorSceneViewSample sample)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_mode?.DescribeView(sample) is not { } plan)
        {
            return null;
        }
        if (m_tool?.DescribeOverlay(sample) is not { Count: > 0 } toolOverlay)
        {
            return plan;
        }
        return new EditorSceneViewPlan
        {
            outputKind = plan.outputKind,
            showContributorGizmos = plan.showContributorGizmos,
            contributorPick = plan.contributorPick,
            commands = plan.commands,
            overlay = [..plan.overlay, ..toolOverlay]
        };
    }

    /// <summary>
    /// Routes input only to this viewport's active mode and tool.
    /// </summary>
    /// <param name="input">
    /// The immutable platform input sample.
    /// </param>
    /// <returns>
    /// A result describing consumption, focus and requested native capture changes.
    /// </returns>
    public EditorSceneInputResult HandleInput(EditorSceneInput input)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_mode is null)
        {
            return default;
        }
        bool keyboard = input.phase is EditorSceneInputPhase.KeyDown or EditorSceneInputPhase.KeyUp;
        if (!keyboard && m_pointer is int captured && input.pointerID != captured)
        {
            return default;
        }
        if (input.phase == EditorSceneInputPhase.Cancel || input.phase == EditorSceneInputPhase.KeyDown && input.key == KeyCode.Escape)
        {
            bool wasCaptured = m_pointer.HasValue;
            Cancel(keyboard ? EditorSceneCancelReason.Escape : EditorSceneCancelReason.CaptureLost);
            return new EditorSceneInputResult(true, release: wasCaptured);
        }

        m_cancelPending = true;
        try
        {
            return RouteInput(input, keyboard);
        }
        catch (Exception failure)
        {
            try
            {
                Cancel(EditorSceneCancelReason.HandlerFailed);
            }
            catch (Exception rollback)
            {
                throw new AggregateException("Scene input and cancellation failed.", failure, rollback);
            }
            throw;
        }
    }

    /// <summary>
    /// Cancels pending interaction and rolls back its History gesture.
    /// </summary>
    /// <param name="reason">
    /// The event that invalidated the interaction.
    /// </param>
    public void Cancel(EditorSceneCancelReason reason)
    {
        if (!m_cancelPending)
        {
            return;
        }
        m_cancelPending = false;
        m_pointer = null;
        m_button = null;
        m_toolOwnsPointer = false;
        try
        {
            m_context?.edits.Complete(commit: false);
        }
        finally
        {
            try
            {
                m_tool?.Cancel(reason);
            }
            finally
            {
                try
                {
                    m_mode?.Cancel(reason);
                }
                finally
                {
                    m_interactionCancelledObservers.snapshot?.Invoke();
                }
            }
        }
    }

    /// <summary>
    /// Cancels and retires this viewport's sessions before closing.
    /// </summary>
    public void Dispose()
    {
        if (!m_disposed)
        {
            m_disposed = true;
            Retire(EditorSceneCancelReason.ViewportClosed);
        }
    }

    internal string? registeredModeID { get; set; }

    internal string viewportID => m_viewportID;

    internal Guid? activeSceneID { get; set; }

    internal bool IsOwnedBy(IEditorInteractionHost host) => ReferenceEquals(m_host, host) && !m_disposed;

    private EditorSceneInputResult RouteInput(
        EditorSceneInput input,
        bool keyboard
    ) {
        bool captured = m_pointer.HasValue;
        bool allowGesture = !keyboard && (captured || input.phase == EditorSceneInputPhase.Down);
        EditorSceneGesture edits = m_context!.edits;
        EditorSceneInputResult result = default;
        bool toolHandled = false;
        if (m_tool is { } tool && (captured ? m_toolOwnsPointer : m_mode?.RouteTool(input) == true))
        {
            result = edits.Dispatch(tool.HandleInput, input, allowGesture);
            toolHandled = result.handled || captured;
        }
        if (!toolHandled && m_mode is { } mode)
        {
            if (edits.isActive && !captured)
            {
                throw new InvalidOperationException("A tool must consume the pointer down that begins its gesture.");
            }
            result = edits.Dispatch(mode.HandleInput, input, allowGesture);
        }
        if (!captured)
        {
            if (result.capture)
            {
                if (!result.handled || input.phase != EditorSceneInputPhase.Down || result.release)
                {
                    throw new InvalidOperationException("Scene capture requires a consumed pointer down.");
                }
                m_pointer = input.pointerID;
                m_button = input.changedButton;
                m_toolOwnsPointer = toolHandled;
            }
            else if (edits.isActive)
            {
                throw new InvalidOperationException("A Scene drag must request capture on pointer down.");
            }
        }
        else if (result.release || input.phase == EditorSceneInputPhase.Up && input.changedButton == m_button)
        {
            edits.Complete(commit: true);
            m_pointer = null;
            m_button = null;
            m_toolOwnsPointer = false;
        }

        bool hasCapture = m_pointer.HasValue;
        return result with { capture = !captured && hasCapture, release = captured && !hasCapture };
    }

    private void Retire(EditorSceneCancelReason reason)
    {
        try
        {
            Cancel(reason);
        }
        finally
        {
            IEditorSceneToolSession? tool = m_tool;
            IEditorSceneModeSession? mode = m_mode;
            m_tool = null;
            m_mode = null;
            m_context = null;
            registeredModeID = null;
            try
            {
                tool?.Dispose();
            }
            finally
            {
                if (mode is not null)
                {
                    try
                    {
                        mode.Dispose();
                    }
                    finally
                    {
                        m_modeRetiredObservers.snapshot?.Invoke();
                    }
                }
            }
        }
    }
}
