using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Describes a command contributed by a project extension.
/// </summary>
/// <param name="id">
/// Stable contribution identifier.
/// </param>
/// <param name="title">
/// Visible command label.
/// </param>
/// <param name="queryID">
/// Host query used to capture the command input.
/// </param>
/// <param name="actionID">
/// Transactional host action used for each edit.
/// </param>
public sealed record AuthoringCommand(
    string id,
    string title,
    string queryID,
    string actionID
);
