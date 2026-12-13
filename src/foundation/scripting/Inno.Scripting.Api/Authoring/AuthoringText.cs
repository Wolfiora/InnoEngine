using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Copies a single document revision for analysis.
/// </summary>
/// <param name="documentID">
/// Stable document identity.
/// </param>
/// <param name="revision">
/// Current document revision.
/// </param>
/// <param name="path">
/// Mounted asset path.
/// </param>
/// <param name="text">
/// Unmodified draft.
/// </param>
public sealed record AuthoringText(
    Guid documentID,
    Guid revision,
    string path,
    string text
);
