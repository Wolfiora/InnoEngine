using System;
using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Contains an immutable resolved toolbar for one interaction area.
/// </summary>
public sealed class EditorToolbarModel
{
    internal EditorToolbarModel(
        IReadOnlyList<EditorToolbarItem> items,
        Guid generation
    ) {
        this.items = items;
        this.generation = generation;
    }

    /// <summary>
    /// Gets visible toolbar commands in deterministic display order.
    /// </summary>
    public IReadOnlyList<EditorToolbarItem> items { get; }

    /// <summary>
    /// Gets the action catalog generation that produced the displayed commands.
    /// </summary>
    public Guid generation { get; }
}
