using Inno.Core.Mathematics;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one line segment in the viewport overlay.
/// </summary>
/// <param name="from">
/// The start in viewport-local logical pixels.
/// </param>
/// <param name="to">
/// The end in viewport-local logical pixels.
/// </param>
/// <param name="color">
/// The line color.
/// </param>
public readonly record struct EditorSceneOverlayLine(
    Vector2 from,
    Vector2 to,
    Color color
);
