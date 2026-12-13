using System;
using System.Numerics;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Describes a worker's viewport in logical coordinates relative to the containing window.
/// </summary>
/// <param name="sessionID">
/// The owning Play session.
/// </param>
/// <param name="generation">
/// The worker generation that produced the image.
/// </param>
/// <param name="viewportID">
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
    Guid sessionID,
    long generation,
    uint viewportID,
    Vector2 origin,
    Vector2 size,
    double scale,
    bool visible,
    bool focused
);
