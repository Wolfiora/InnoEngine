using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Carries a frozen query result and target identity for one invocation.
/// </summary>
/// <param name="generation">
/// Published worker generation.
/// </param>
/// <param name="revision">
/// Host query revision.
/// </param>
/// <param name="targetID">
/// Persistent document target.
/// </param>
/// <param name="document">
/// Frozen query result encoded as JSON.
/// </param>
/// <param name="input">
/// User-supplied command argument.
/// </param>
public sealed record AuthoringQuery(
    long generation,
    long revision,
    Guid targetID,
    string document,
    string input
);
