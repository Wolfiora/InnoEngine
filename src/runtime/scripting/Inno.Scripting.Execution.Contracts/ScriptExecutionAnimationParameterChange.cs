using System;

namespace Inno.Scripting.Execution;

/// <summary>
/// Changes one input of an exact animation playback without replacing its clocks or state.
/// </summary>
/// <param name="controllerID">
/// The expected controller asset identity.
/// </param>
/// <param name="playbackID">
/// The expected playback instance identity.
/// </param>
/// <param name="parameterID">
/// The declared parameter identity.
/// </param>
/// <param name="isFloat">
/// True for a float; otherwise both values encode Boolean values as zero or one.
/// </param>
/// <param name="before">
/// The last observed value.
/// </param>
/// <param name="after">
/// The requested value.
/// </param>
public sealed record ScriptExecutionAnimationParameterChange(
    Guid controllerID,
    Guid playbackID,
    Guid parameterID,
    bool isFloat,
    float before,
    float after
) {
    /// <summary>
    /// Checks detached identifiers and value shape independently of the current playback.
    /// </summary>
    /// <returns>
    /// Whether the request has a valid wire representation.
    /// </returns>
    public bool IsValid()
        => controllerID != Guid.Empty && playbackID != Guid.Empty && parameterID != Guid.Empty
           && float.IsFinite(before) && float.IsFinite(after)
           && (isFloat || before is 0f or 1f && after is 0f or 1f);
}
