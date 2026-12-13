using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Requests a property edit against the queried target.
/// </summary>
/// <param name="path">
/// Host-relative path.
/// </param>
/// <param name="value">
/// New property value encoded as JSON.
/// </param>
public sealed record AuthoringEdit(
    string path,
    string value
);
