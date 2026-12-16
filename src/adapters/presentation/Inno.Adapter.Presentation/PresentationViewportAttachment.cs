using System.Numerics;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Describes a worker's viewport in logical coordinates relative to the containing window.
/// </summary>
/// <param name="output">
/// The logical output, independent of its location in the editor layout.
/// </param>
/// <param name="workerGeneration">
/// The worker generation that produced the image.
/// </param>
/// <param name="windowID">
/// The containing presentation window identity.
/// </param>
/// <param name="origin">
/// The upper left corner in logical units.
/// </param>
/// <param name="size">
/// The extent in logical units.
/// </param>
/// <param name="scale">
/// The window's physical pixels per logical unit.
/// </param>
/// <param name="visible">
/// Whether the host can expose this viewport.
/// </param>
/// <param name="focused">
/// Whether the viewport owns keyboard input in the active window.
/// </param>
public sealed record PresentationViewportAttachment(
    PresentationOutputAddress output,
    long workerGeneration,
    uint windowID,
    Vector2 origin,
    Vector2 size,
    double scale,
    bool visible,
    bool focused
);
