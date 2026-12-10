using System.Collections.Generic;
using Inno.Core.Mathematics;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes the selected mode's output and viewport chrome.
/// </summary>
public sealed class EditorSceneViewPlan
{
    /// <summary>
    /// Gets the output kind selected by the mode.
    /// </summary>
    public required string outputKind { get; init; }

    /// <summary>
    /// Gets whether the mode wants the output contributor's world-space gizmos.
    /// </summary>
    public bool showContributorGizmos { get; init; }

    /// <summary>
    /// Gets this frame's optional contributor selection request in viewport-local logical pixels.
    /// </summary>
    public Vector2? contributorPick { get; init; }

    /// <summary>
    /// Gets the mode's screen-space overlay lines for this frame.
    /// </summary>
    public IReadOnlyList<EditorSceneOverlayLine> overlay { get; init; } = [];

    /// <summary>
    /// Gets the shared action commands shown in the viewport toolbar.
    /// </summary>
    public IReadOnlyList<EditorSceneCommand> commands { get; init; } = [];
}
