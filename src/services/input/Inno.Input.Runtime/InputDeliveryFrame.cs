using System;
using System.Collections.Generic;

namespace Inno.Input.Runtime;

/// <summary>
/// Allows the session's delivery owner to acknowledge transitions before gameplay action evaluation.
/// </summary>
/// <remarks>
/// Valid only during the synchronous routing callback on the session thread. Acknowledgement never
/// alters the immutable raw snapshot. Hardware releases and focus losses always retire admitted state.
/// </remarks>
public sealed class InputDeliveryFrame
{
    private HashSet<int>? m_consumed;
    private HashSet<int>? m_consumedDevices;
    private bool m_closed;

    internal InputDeliveryFrame(InputSnapshot raw)
    {
        this.raw = raw;
    }

    /// <summary>
    /// Gets the unfiltered immutable input captured for the session.
    /// </summary>
    public InputSnapshot raw { get; }

    /// <summary>
    /// Suppresses gameplay admission of the indexed keyboard, pointer or text transition.
    /// </summary>
    /// <param name="index">
    /// The index into <see cref="InputSnapshot.changes"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The index does not identify a transition in this frame.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The delivery callback already returned.
    /// </exception>
    public void Consume(int index)
    {
        ObjectDisposedException.ThrowIf(m_closed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, raw.changes.Count);
        (m_consumed ??= []).Add(index);
    }

    /// <summary>
    /// Suppresses the indexed device value for gameplay. Connection lifetime changes always apply.
    /// </summary>
    /// <param name="index">
    /// The index into <see cref="InputSnapshot.deviceChanges"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The index does not identify a device transition in this frame.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The delivery callback already returned.
    /// </exception>
    public void ConsumeDevice(int index)
    {
        ObjectDisposedException.ThrowIf(m_closed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, raw.deviceChanges.Count);
        (m_consumedDevices ??= []).Add(index);
    }

    internal bool Consumed(int index) => m_consumed?.Contains(index) == true;

    internal bool ConsumedDevice(int index) => m_consumedDevices?.Contains(index) == true;

    internal void Close() => m_closed = true;
}
