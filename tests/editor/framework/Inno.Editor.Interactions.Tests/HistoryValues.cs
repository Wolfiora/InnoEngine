using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Interactions.Tests;

internal sealed class HistoryValues
{
    private readonly HashSet<(int slot, EditorHistoryDirection direction)> m_blocked = [];
    private readonly Dictionary<int, int> m_values = [];

    internal int applicationCount { get; set; }

    internal int GetValue(int slot) => m_values.TryGetValue(slot, out int value) ? value : 0;

    internal void SetValue(
        int slot,
        int value
    ) => m_values[slot] = value;

    internal void Block(
        int slot,
        EditorHistoryDirection direction
    ) => m_blocked.Add((slot, direction));

    internal void Unblock(
        int slot,
        EditorHistoryDirection direction
    ) => m_blocked.Remove((slot, direction));

    internal bool IsBlocked(
        int slot,
        EditorHistoryDirection direction
    ) => m_blocked.Contains((slot, direction));
}
