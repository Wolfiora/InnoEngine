using System;

namespace Inno.Scripting.Execution;

/// <summary>
/// Identifies one execution generation for the lifetime of its owning project session.
/// </summary>
/// <param name="productBuildID">
/// The build identity of the shipped Editor entry shared by both peers.
/// </param>
/// <param name="sessionID">
/// The project session owned by the Editor.
/// </param>
/// <param name="generation">
/// The positive generation sequence number within that session.
/// </param>
public readonly record struct ScriptExecutionIdentity(
    Guid productBuildID,
    Guid sessionID,
    long generation
);
