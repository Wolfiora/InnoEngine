using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

/// <summary>
/// Supplies the authoring scene set and presents detached Play projections.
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
    /// Presents the detached projections of the published worker generation without creating a local scene world.
    /// </summary>
    /// <param name="execution">
    /// The Play execution session whose published worker owns the runtime world.
    /// </param>
    /// <returns>
    /// A lease that restores the Edit presentation when disposed.
    /// </returns>
    IDisposable BeginPlayMode(ScriptExecutionSession execution);
}
