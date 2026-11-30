using System;
using Inno.Core.Mathematics;
using Inno.Input;

namespace Inno.UI;

/// <summary>
/// Carries an immutable session frame and an explicit pointer mapping into a UI surface.
/// The backend consumes snapshot.changes in delivery order; composition and devices remain readable
/// without retaining platform buffers or plugin instances.
/// </summary>
public sealed class UIInputSnapshot
{
    private readonly Vector2 m_origin;
    private readonly Vector2 m_scale;

    /// <summary>
    /// Borrows one immutable frame and maps its source pointer coordinates into the destination surface.
    /// This value may be retained after the frame ends. Construct a new value when the surface mapping changes.
    /// </summary>
    /// <param name="snapshot">
    /// The immutable frame admitted by the owning viewport, including ordered transitions.
    /// </param>
    /// <param name="origin">
    /// The surface origin in source coordinates, subtracted before scaling.
    /// </param>
    /// <param name="scale">
    /// Positive finite scale per axis; null selects one surface unit per source unit.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A mapping value is not finite or a scale is not positive.
    /// </exception>
    public UIInputSnapshot(
        InputSnapshot snapshot,
        Vector2 origin = default,
        Vector2? scale = null
    ) {
        ArgumentNullException.ThrowIfNull(snapshot);
        Vector2 actualScale = scale ?? new Vector2(1f, 1f);
        if (!float.IsFinite(origin.x) || !float.IsFinite(origin.y)
            || !float.IsFinite(actualScale.x) || !float.IsFinite(actualScale.y)
            || actualScale.x <= 0f || actualScale.y <= 0f
        ) {
            throw new ArgumentException("UI pointer mapping must be finite with positive scale.");
        }
        this.snapshot = snapshot;
        m_origin = origin;
        m_scale = actualScale;
    }

    /// <summary>
    /// Gets the immutable session input, including composition, devices and delivery order.
    /// Pointer coordinates in this frame are source coordinates; use MapPointer for surface coordinates.
    /// </summary>
    public InputSnapshot snapshot { get; }

    /// <summary>
    /// Gets the final pointer position in surface coordinates.
    /// </summary>
    public Vector2 mousePosition => MapPointer(snapshot.mousePosition);

    /// <summary>
    /// Applies the same mapping to an ordered pointer transition as to the final frame position.
    /// Wheel deltas are not pointer positions and must not be mapped with this method.
    /// </summary>
    /// <param name="position">
    /// Pointer coordinates from the source frame.
    /// </param>
    /// <returns>
    /// Pointer coordinates in the destination surface.
    /// </returns>
    public Vector2 MapPointer(Vector2 position)
        => new((position.x - m_origin.x) * m_scale.x, (position.y - m_origin.y) * m_scale.y);
}
