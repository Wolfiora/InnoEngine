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
    /// Gets the connection factory selected for the Game View.
    /// </summary>
    public required InputBackend inputBackend { get; init; }

    /// <summary>
    /// Gets the bounded input snapshot encoder.
    /// </summary>
    public required Func<InputSnapshot, ReadOnlyMemory<byte>> encodeInput { get; init; }

    /// <summary>
    /// Gets the optional retirement check for services sharing the execution budget.
    /// Play preparation resumes on a later frame while this callback returns false.
    /// </summary>
    public Func<bool>? tryQuiesce { get; init; }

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
