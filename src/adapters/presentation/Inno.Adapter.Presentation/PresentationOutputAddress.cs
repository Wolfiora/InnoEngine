using System;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Identifies one logical presentation output within its owning execution session.
/// </summary>
/// <param name="sessionID">
/// The nonempty execution session identity.
/// </param>
/// <param name="viewportID">
/// The stable viewport identity, unchanged by docking or resizing.
/// </param>
public readonly record struct PresentationOutputAddress(
    Guid sessionID,
    string viewportID
);
