namespace Inno.Editor.Interactions;

/// <summary>
/// Identifies the event retiring transient Scene viewport state.
/// </summary>
public enum EditorSceneCancelReason
{
    /// <summary>
    /// The user pressed Escape.
    /// </summary>
    Escape,
    /// <summary>
    /// The viewport lost keyboard focus.
    /// </summary>
    FocusLost,
    /// <summary>
    /// The platform cancelled or revoked pointer capture.
    /// </summary>
    CaptureLost,
    /// <summary>
    /// The selected Scene mode changed.
    /// </summary>
    ModeChanged,
    /// <summary>
    /// The selected Scene tool changed.
    /// </summary>
    ToolChanged,
    /// <summary>
    /// The preview generation was replaced or retired.
    /// </summary>
    PreviewRetired,
    /// <summary>
    /// The current generation of editor extensions retired.
    /// </summary>
    ExtensionsReloaded,
    /// <summary>
    /// The Scene viewport was closed.
    /// </summary>
    ViewportClosed,
    /// <summary>
    /// An input handler failed before the current gesture completed.
    /// </summary>
    HandlerFailed
}
