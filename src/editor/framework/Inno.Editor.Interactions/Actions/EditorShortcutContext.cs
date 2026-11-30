using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Editor.Interactions;

/// <summary>
/// Borrows the focused area's explicit targets while a presentation binding captures action input.
/// </summary>
/// <remarks>
/// Use only during the synchronous capture callback. This context exposes no History, execution service or host.
/// Target objects belong to their domain; reading them does not transfer ownership or permit retaining them after retirement.
/// </remarks>
public sealed class EditorShortcutContext
{
    internal EditorShortcutContext(EditorActionContext context)
    {
        this.area = context.area;
        this.target = context.target;
        this.targets = Array.AsReadOnly(context.targets.ToArray());
    }

    /// <summary>
    /// Gets the focused interaction area.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets the primary borrowed target, or null for a targetless binding.
    /// </summary>
    public object? target { get; }

    /// <summary>
    /// Gets the ordered borrowed targets in a read-only collection.
    /// </summary>
    public IReadOnlyList<object> targets { get; }
}
