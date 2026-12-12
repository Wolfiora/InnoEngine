using System;
using System.Collections.Generic;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Displays a frame ruler, playhead and one lane of keys for an editor document.
/// The caller owns playback, document edits and history.
/// </summary>
public sealed class AvaloniaTimeline
{
    private readonly AvaloniaTimelineCanvas m_canvas;

    /// <summary>
    /// Creates a timeline for an immutable key snapshot on the Avalonia UI thread.
    /// </summary>
    /// <param name="frameCount">
    /// The positive number of frames, starting at frame zero.
    /// </param>
    /// <param name="keys">
    /// The keys to display. Keys outside the frame range are ignored.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The frame count is less than one.
    /// </exception>
    public AvaloniaTimeline(
        int frameCount,
        IReadOnlyList<EditorTimelineKey> keys
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);
        ArgumentNullException.ThrowIfNull(keys);
        m_canvas = new AvaloniaTimelineCanvas(frameCount, [keys], 0, compact: false) { Focusable = true };
    }

    internal AvaloniaTimeline(
        int frameCount,
        IReadOnlyList<IReadOnlyList<EditorTimelineKey>> rows,
        int activeRow
    ) {
        m_canvas = new AvaloniaTimelineCanvas(frameCount, rows, activeRow, compact: true) { Focusable = true };
    }

    /// <summary>
    /// Gets or sets whether to display the optional spans instead of editable key markers.
    /// </summary>
    public bool showSpans
    {
        get => m_canvas.showSpans;
        set => m_canvas.showSpans = value;
    }

    /// <summary>
    /// Occurs when the user scrubs to a frame.
    /// </summary>
    public event Action<int>? scrubbed
    {
        add => m_canvas.scrubbed += value;
        remove => m_canvas.scrubbed -= value;
    }

    /// <summary>
    /// Occurs when the user selects a key by its ID.
    /// </summary>
    public event Action<Guid>? selected
    {
        add => m_canvas.selected += value;
        remove => m_canvas.selected -= value;
    }

    /// <summary>
    /// Requests a key move after a completed drag, with the key ID and destination frame.
    /// </summary>
    public event Action<Guid, int>? moveRequested
    {
        add => m_canvas.moveRequested += value;
        remove => m_canvas.moveRequested -= value;
    }

    /// <summary>
    /// Requests deleting the current selected key from the focused timeline.
    /// </summary>
    public event Action? deleteRequested
    {
        add => m_canvas.deleteRequested += value;
        remove => m_canvas.deleteRequested -= value;
    }

    /// <summary>
    /// Requests adding a key at the current frame from the focused timeline.
    /// </summary>
    public event Action? addRequested
    {
        add => m_canvas.addRequested += value;
        remove => m_canvas.addRequested -= value;
    }

    /// <summary>
    /// Gets the timeline canvas. Mount it in only one parent at a time.
    /// </summary>
    /// <typeparam name="TView">
    /// A presentation view type assignable from the canvas, such as Avalonia's Control.
    /// </typeparam>
    /// <returns>
    /// The same canvas throughout this timeline's lifetime.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The requested type does not match the canvas.
    /// </exception>
    public TView GetView<TView>()
        where TView : class
            => m_canvas as TView ?? throw new InvalidOperationException("The requested view type is not supported by this timeline.");

    /// <summary>
    /// Displays the caller's current frame and key selection without raising interaction events.
    /// </summary>
    /// <param name="frame">
    /// The current frame, clamped to the timeline range.
    /// </param>
    /// <param name="key">
    /// The selected key ID, or an empty ID when no key is selected.
    /// </param>
    public void SetCursor(
        int frame,
        Guid key
    ) => m_canvas.SetCursor(frame, key);

    internal event Action<int, EditorTimelineKey?>? rowSelected
    {
        add => m_canvas.rowSelected += value;
        remove => m_canvas.rowSelected -= value;
    }

    internal event Action<int, Guid, int>? rowMoveRequested
    {
        add => m_canvas.rowMoveRequested += value;
        remove => m_canvas.rowMoveRequested -= value;
    }
}
