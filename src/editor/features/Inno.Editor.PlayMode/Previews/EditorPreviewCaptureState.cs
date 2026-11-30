namespace Inno.Editor.PlayMode;

/// <summary>
/// Describes the latest PNG capture requested for one preview.
/// </summary>
public enum EditorPreviewCaptureState
{
    /// <summary>
    /// No capture has been requested.
    /// </summary>
    None,

    /// <summary>
    /// The GPU readback has started and the file has not been written yet.
    /// </summary>
    Pending,

    /// <summary>
    /// The PNG file has been written completely.
    /// </summary>
    Completed,

    /// <summary>
    /// The readback, encoding or file write failed; the snapshot carries the reason.
    /// </summary>
    Failed
}
