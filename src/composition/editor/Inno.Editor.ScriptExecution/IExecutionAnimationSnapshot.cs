using System;
using Inno.Runtime;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Adapts session-owned Animation slots to the worker checkpoint and Editor inspection without retaining generation objects.
/// </summary>
public interface IExecutionAnimationSnapshot
{
    /// <summary>
    /// Captures live playback state at a simulation boundary.
    /// </summary>
    /// <param name="world">
    /// The source session.
    /// </param>
    /// <param name="byteLimit">
    /// Maximum allowed detached bytes.
    /// </param>
    /// <returns>
    /// An immutable snapshot, or empty memory for an idle service.
    /// </returns>
    ReadOnlyMemory<byte> Capture(
        RuntimeSession world,
        int byteLimit
    );

    /// <summary>
    /// Rebinds playback in a prepared session. Reject unresolved targets by throwing before publication.
    /// </summary>
    /// <param name="world">
    /// The replacement session after Scene and clock restoration.
    /// </param>
    /// <param name="snapshot">
    /// The source playback data, or empty memory to clear previously prepared slots.
    /// </param>
    void Restore(
        RuntimeSession world,
        ReadOnlyMemory<byte> snapshot
    );

    /// <summary>
    /// Inspects, edits or explicitly starts one controller playback between frames.
    /// </summary>
    /// <param name="world">
    /// The live Play session.
    /// </param>
    /// <param name="query">
    /// The serialized controller query from the Editor.
    /// </param>
    /// <returns>
    /// The serialized observation, or null when the query is rejected.
    /// </returns>
    ReadOnlyMemory<byte>? Inspect(
        RuntimeSession world,
        ReadOnlyMemory<byte> query
    );
}
