using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Opens an independent preview of the selected scene for a panel's visible interval.
/// </summary>
/// <param name="initializer">
/// Stable worker initializer identity or empty for an unchanged copy.
/// </param>
/// <param name="initialState">
/// Initial data for the selected initializer.
/// </param>
/// <param name="paused">
/// Whether to advance only on explicit steps.
/// </param>
public sealed record AuthoringPreview(
    Guid initializer,
    byte[] initialState,
    bool paused
);
