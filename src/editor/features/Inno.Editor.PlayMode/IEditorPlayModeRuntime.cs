using System;
using Inno.Runtime;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Supplies the active Play session to Editor host features.
/// </summary>
public interface IEditorPlayModeRuntime
{
    /// <summary>
    /// Gets the active session borrowed for the current Editor operation, or null outside Play Mode.
    /// </summary>
    RuntimeSession? session { get; }

    /// <summary>
    /// Exchanges one opaque Animation controller query with the isolated Play worker on the Editor owner thread.
    /// </summary>
    /// <param name="query">
    /// The bounded serialized query owned by the Animation adapters.
    /// </param>
    /// <param name="edit">
    /// Whether the query may change or start playback, which invalidates earlier Play checkpoints.
    /// </param>
    /// <returns>
    /// The serialized observation, or null outside isolated Play or when the worker rejects the query.
    /// </returns>
    ReadOnlyMemory<byte>? InspectAnimation(
        ReadOnlyMemory<byte> query,
        bool edit
    );
}
