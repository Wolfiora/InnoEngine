using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Runtime;

namespace Inno.Editor.Scene;

/// <summary>
/// Creates isolated runtime scene sessions from the current editable scene set.
/// </summary>
public interface IEditorScenePlayMode
{
    /// <summary>
    /// Captures the latest editable scenes in load order for an isolated runtime owner.
    /// </summary>
    /// <param name="maximumScenes">
    /// Maximum scene count accepted by the receiving owner.
    /// </param>
    /// <param name="maximumBytes">
    /// Maximum combined encoded size accepted by the receiving owner.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels capture before or between scene payloads.
    /// </param>
    /// <returns>
    /// The persistent active-scene identity and detached payloads. Capture does not change scene presentation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// A Play presentation transition is underway or a Play session is already presented.
    /// </exception>
    (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) CaptureStartSceneSet(
        int maximumScenes,
        int maximumBytes,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Captures the editable scene set and materializes independent runtime copies in the supplied session.
    /// </summary>
    /// <param name="runtimeSession">
    /// The isolated Play Mode session that receives the immutable start snapshot and owns editor-side
    /// operations performed against the runtime copies.
    /// </param>
    /// <param name="inspectObject">
    /// Optional remote Play owner. Empty input reads an object's properties. Nonempty input applies property changes.
    /// The owner must reject unavailable objects by throwing and remain available until the lease is released.
    /// </param>
    /// <returns>
    /// A lease that presents the runtime copies to editor features, prevents their persistence, and
    /// restores the Edit presentation when disposed.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="runtimeSession"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when another Play Mode lease is active, the target world is not empty, or the snapshot
    /// cannot be materialized atomically.
    /// </exception>
    IDisposable BeginPlayMode(
        RuntimeSession runtimeSession,
        Func<Guid, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? inspectObject = null
    );

    /// <summary>
    /// Updates the suspended Play presentation from the running world's hierarchy at a frame boundary.
    /// </summary>
    /// <param name="sceneIDs">
    /// Persistent scene identities in the same order as the payloads.
    /// </param>
    /// <param name="activeSceneID">
    /// The active scene in the running world.
    /// </param>
    /// <param name="payloads">
    /// Detached scene graphs captured between frames.
    /// </param>
    void RefreshPlayMode(
        IReadOnlyList<Guid> sceneIDs,
        Guid? activeSceneID,
        IReadOnlyList<ReadOnlyMemory<byte>> payloads
    );
}
