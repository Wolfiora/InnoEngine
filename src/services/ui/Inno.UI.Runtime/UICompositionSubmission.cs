using System;
using Inno.Core.Mathematics;

namespace Inno.UI.Runtime;

/// <summary>
/// Describes one UI-neutral composition submission targeting a post-world-color, pre-present render stage.
/// </summary>
public sealed class UICompositionSubmission
{
    /// <summary>
    /// Creates one validated immutable UI composition submission.
    /// </summary>
    /// <param name="viewID">
    /// The stable view or output identifier that owns this composition stream.
    /// </param>
    /// <param name="version">
    /// The strictly positive, monotonic per-view submission version.
    /// </param>
    /// <param name="viewport">
    /// The destination viewport rectangle in target pixel coordinates (supporting letterboxed or multi-view regions).
    /// </param>
    /// <param name="scale">
    /// The positive finite physical-to-logical scale factor for the view.
    /// </param>
    /// <param name="color">
    /// The finite RGBA color and alpha multiplier applied when compositing this UI layer.
    /// </param>
    /// <param name="frame">
    /// The immutable backend-neutral frame delta containing incremental resource updates, releases, and ordered draws.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A view identifier, viewport, scale, or color channel is invalid.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="version"/> is zero or <paramref name="scale"/> is not positive and finite.
    /// </exception>
    public UICompositionSubmission(
        string viewID,
        ulong version,
        Rect viewport,
        float scale,
        Color color,
        UIRenderFrame frame
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewID);
        ArgumentOutOfRangeException.ThrowIfZero(version);
        ArgumentNullException.ThrowIfNull(frame);
        if (!float.IsFinite(viewport.x) || !float.IsFinite(viewport.y)
            || !float.IsFinite(viewport.width) || !float.IsFinite(viewport.height)
            || viewport.width <= 0f || viewport.height <= 0f
        ) {
            throw new ArgumentException("Composition viewport must have finite coordinates and positive extents.", nameof(viewport));
        }
        if (!float.IsFinite(scale) || scale <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), "Composition scale must be finite and positive.");
        }
        if (!float.IsFinite(color.r) || !float.IsFinite(color.g)
            || !float.IsFinite(color.b) || !float.IsFinite(color.a)
        ) {
            throw new ArgumentException("Composition color channels must be finite.", nameof(color));
        }

        this.viewID = viewID.Trim();
        this.version = version;
        this.viewport = viewport;
        this.scale = scale;
        this.color = color;
        this.frame = frame;
    }

    /// <summary>
    /// Gets the stable view or output identifier.
    /// </summary>
    public string viewID { get; }

    /// <summary>
    /// Gets the monotonic per-view submission version.
    /// </summary>
    public ulong version { get; }

    /// <summary>
    /// Gets the destination viewport rectangle in target pixel coordinates.
    /// </summary>
    public Rect viewport { get; }

    /// <summary>
    /// Gets the physical-to-logical scale factor for the view.
    /// </summary>
    public float scale { get; }

    /// <summary>
    /// Gets the RGBA color and alpha multiplier for compositing.
    /// </summary>
    public Color color { get; }

    /// <summary>
    /// Gets the backend-neutral UI resource delta and ordered draw commands.
    /// </summary>
    public UIRenderFrame frame { get; }
}
