using System;
using Inno.Core.Graphs;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Describes a state to present on the shared graph canvas.
/// </summary>
/// <param name="id">
/// Stable non-empty node identifier within this graph.
/// </param>
/// <param name="title">
/// Display title.
/// </param>
/// <param name="position">
/// Top-left corner in graph coordinates.
/// </param>
/// <param name="isDefault">
/// Whether to mark the node as the entry state.
/// </param>
public sealed record AvaloniaStateGraphNode(
    Guid id,
    string title,
    GraphPosition position,
    bool isDefault = false
);
