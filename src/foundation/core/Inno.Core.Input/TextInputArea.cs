using System;

namespace Inno.Core.Input;

/// <summary>
/// Describes the caret rectangle for platform text entry in the input surface's logical coordinates.
/// Values are copied across host boundaries; they contain no window or platform ownership.
/// </summary>
public sealed record TextInputArea
{
    /// <summary>
    /// Creates a finite caret rectangle with positive extents.
    /// </summary>
    /// <param name="x">
    /// Horizontal caret position relative to the input surface.
    /// </param>
    /// <param name="y">
    /// Vertical caret position, increasing downward.
    /// </param>
    /// <param name="width">
    /// Positive caret width in logical input units.
    /// </param>
    /// <param name="height">
    /// Positive text line height in logical input units.
    /// </param>
    public TextInputArea(
        float x,
        float y,
        float width,
        float height
    ) {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(width) || !float.IsFinite(height)
            || width <= 0f || height <= 0f
        ) {
            throw new ArgumentException("Text input requires a finite caret rectangle with positive extents.");
        }
        this.x = x;
        this.y = y;
        this.width = width;
        this.height = height;
    }

    /// <summary>
    /// Gets the caret's horizontal position.
    /// </summary>
    public float x { get; }

    /// <summary>
    /// Gets the caret's vertical position.
    /// </summary>
    public float y { get; }

    /// <summary>
    /// Gets the caret width.
    /// </summary>
    public float width { get; }

    /// <summary>
    /// Gets the text line height.
    /// </summary>
    public float height { get; }
}
