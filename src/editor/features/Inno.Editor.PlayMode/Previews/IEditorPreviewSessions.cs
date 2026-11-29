using System;
using System.Collections.Generic;
using Inno.Editor.Rendering;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Reads independent scene previews owned by the current Editor workspace.
/// </summary>
/// <remarks>
/// Query on the workspace owner thread. Start, pause, step and stop through the declared preview actions;
/// read snapshots do not transfer lifetime ownership. Disposing the requesting action client retires its previews.
/// </remarks>
public interface IEditorPreviewSessions
{
    /// <summary>
    /// Captures the current previews as independently readable neutral records.
    /// </summary>
    /// <returns>
    /// Snapshots ordered by preview identity, excluding unpublished candidates.
    /// </returns>
    IReadOnlyList<EditorPreviewSnapshot> Capture();

    /// <summary>
    /// Reads the last submitted output without allocating or changing a preview.
    /// </summary>
    /// <param name="previewID">
    /// The preview identity returned by capture or the start action.
    /// </param>
    /// <param name="output">
    /// Borrowed device-generation output; do not retain it after resize, preview retirement or device replacement.
    /// Draw through IEditorPreviewService. A submitted output may still be warming up.
    /// </param>
    /// <returns>
    /// True when an active preview has an accepted output, otherwise false. Requires the workspace owner thread.
    /// </returns>
    bool TryGetOutput(
        Guid previewID,
        out EditorPreviewHandle output
    );
}
