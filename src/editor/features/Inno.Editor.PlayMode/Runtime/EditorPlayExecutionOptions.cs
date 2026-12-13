using System;
using Inno.Input;
using Inno.Scripting.Reload;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Supplies the desktop Play loop with project-owned execution, viewport input and presentation.
/// </summary>
public sealed class EditorPlayExecutionOptions
{
    /// <summary>
    /// Gets the factory for one isolated Play world.
    /// </summary>
    public required Func<ScriptExecutionSession> createSession { get; init; }

    /// <summary>
    /// Gets the factory for the Game View's session-scoped input endpoint.
    /// </summary>
    public required Func<IInputBackend> createInput { get; init; }

    /// <summary>
    /// Gets the bounded input snapshot encoder.
    /// </summary>
    public required Func<InputSnapshot, ReadOnlyMemory<byte>> encodeInput { get; init; }

    /// <summary>
    /// Gets the action that releases the Game View image and its input generation.
    /// </summary>
    public required Action releaseOutput { get; init; }
}
