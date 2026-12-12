using System;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Describes a directed transition between two states.
/// </summary>
/// <param name="id">
/// Stable non-empty edge identifier within this graph.
/// </param>
/// <param name="from">
/// Source node identifier.
/// </param>
/// <param name="to">
/// Destination node identifier.
/// </param>
public sealed record AvaloniaStateGraphEdge(
    Guid id,
    Guid from,
    Guid to
);
