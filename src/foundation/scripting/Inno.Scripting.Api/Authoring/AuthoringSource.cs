using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Contains a detached source obtained from the project's asset catalog.
/// </summary>
/// <param name="persistentID">
/// Stable identity of the imported asset.
/// </param>
/// <param name="path">
/// Host-relative path.
/// </param>
/// <param name="content">
/// Original source bytes.
/// </param>
public sealed record AuthoringSource(
    Guid persistentID,
    string path,
    byte[] content
);
