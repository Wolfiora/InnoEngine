using System.Numerics;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Copies one interactive image's final presentation state without retaining backend controls.
/// </summary>
/// <param name="id">
/// The host-owned rendering identity supplied when drawing.
/// </param>
/// <param name="viewportID">
/// Presentation viewport containing the image.
/// </param>
/// <param name="origin">
/// Image origin relative to that viewport's platform window, in logical pixels.
/// </param>
/// <param name="size">
/// Image size in logical pixels.
/// </param>
/// <param name="focused">
/// Whether this image control owns input after the complete frame.
/// </param>
/// <param name="hovered">
/// Whether the image can receive pointer input through the current presentation layers.
/// </param>
public sealed record PresentationViewportInput(
    string id,
    uint viewportID,
    Vector2 origin,
    Vector2 size,
    bool focused,
    bool hovered
);
