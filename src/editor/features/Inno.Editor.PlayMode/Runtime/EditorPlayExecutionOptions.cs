using System;
using Inno.Core.Execution;
using Inno.Input;
using Inno.Input.Runtime;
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
    /// Gets the input router shared with the application's local sessions.
    /// </summary>
    public required InputRouter input { get; init; }

    /// <summary>
    /// Gets the factory for the Game View's session-scoped input endpoint.
    /// </summary>
    public required Func<IInputBackend> createInput { get; init; }

    /// <summary>
    /// Gets the bounded input snapshot encoder.
    /// </summary>
    public required Func<InputSnapshot, ReadOnlyMemory<byte>> encodeInput { get; init; }

    /// <summary>
    /// Gets the optional callback that suspends Edit-only services and registers each acquired lease
    /// with the Play lifetime before acquiring another. The lifetime releases those leases after the
    /// worker retires, including when the callback fails partway through.
    /// </summary>
    public Action<LifetimeScope>? beginPublishedPlay { get; init; }

    /// <summary>
    /// Gets the action that releases the Game View image and its input generation.
    /// </summary>
    public required Action releaseOutput { get; init; }
}
