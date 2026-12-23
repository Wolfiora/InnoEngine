using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Input;
using Inno.Core.Mathematics;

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

    internal InputSnapshot ForViews(
        HashSet<MouseButton> capturedButtons,
        HashSet<KeyCode> capturedKeys
    ) {
        if (m_consumed is null && capturedButtons.Count == 0 && capturedKeys.Count == 0) return raw;

        var changes = new List<InputChange>(raw.changes.Count);
        Vector2 scroll = default;
        for (int index = 0; index < raw.changes.Count; index++)
        {
            InputChange change = raw.changes[index];
            bool skip = Consumed(index);
            switch (change.kind)
            {
                case InputChangeKind.ButtonPressed:
                    if (skip) capturedButtons.Add(change.button);
                    break;
                case InputChangeKind.ButtonReleased:
                    // A press routed to a world view must still release when the pointer ends over a HUD.
                    skip = capturedButtons.Remove(change.button);
                    break;
                case InputChangeKind.KeyPressed:
                    if (skip && !change.repeat) capturedKeys.Add(change.key);
                    skip |= capturedKeys.Contains(change.key);
                    break;
                case InputChangeKind.KeyReleased:
                    skip = capturedKeys.Remove(change.key);
                    break;
                case InputChangeKind.Scrolled:
                    if (!skip) scroll += change.position;
                    break;
                case InputChangeKind.FocusLost:
                    capturedKeys.Clear();
                    capturedButtons.Clear();
                    skip = false;
                    break;
            }
            if (!skip) changes.Add(change);
        }

        return new InputSnapshot(
            raw.frameIndex,
            keysDown: Enum.GetValues<KeyCode>().Where(key => raw.IsKeyDown(key) && !capturedKeys.Contains(key)),
            keysPressed: changes.Where(static item => item.kind == InputChangeKind.KeyPressed && !item.repeat)
                .Select(static item => item.key),
            keysReleased: changes.Where(static item => item.kind == InputChangeKind.KeyReleased).Select(static item => item.key),
            mouseButtonsDown: Enum.GetValues<MouseButton>()
                .Where(button => raw.IsMouseButtonDown(button) && !capturedButtons.Contains(button)),
            mouseButtonsPressed: changes.Where(static item => item.kind == InputChangeKind.ButtonPressed)
                .Select(static item => item.button),
            mouseButtonsReleased: changes.Where(static item => item.kind == InputChangeKind.ButtonReleased)
                .Select(static item => item.button),
            mousePosition: raw.mousePosition,
            mouseDelta: raw.mouseDelta,
            scrollDelta: scroll,
            modifiers: raw.modifiers,
            textInput: changes.Where(static item => item.kind == InputChangeKind.TextCommitted)
                .Select(static item => item.text ?? string.Empty),
            changes: changes,
            composition: raw.composition
        ).WithDevices(raw.devices, raw.deviceChanges);
    }

    internal void Close() => m_closed = true;
}
