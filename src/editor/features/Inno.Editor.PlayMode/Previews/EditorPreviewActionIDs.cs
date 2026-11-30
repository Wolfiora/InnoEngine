namespace Inno.Editor.PlayMode;

/// <summary>
/// Identifies preview operations shared by presentation and automation clients.
/// </summary>
public static class EditorPreviewActionIDs
{
    /// <summary>
    /// Configures the client's preview output using EditorPreviewRender arguments; requires a rendering host.
    /// </summary>
    public const string C_RENDER = "preview/render";

    /// <summary>
    /// Writes the client's latest rendered preview output to a PNG file using EditorPreviewCapture arguments.
    /// </summary>
    public const string C_CAPTURE = "preview/capture";

    /// <summary>
    /// Starts an independent copy of a source scene using EditorPreviewStart arguments.
    /// </summary>
    public const string C_START = "preview/start";

    /// <summary>
    /// Stops the client's preview addressed by its returned runtime scene reference.
    /// </summary>
    public const string C_STOP = "preview/stop";

    /// <summary>
    /// Pauses the client's preview without releasing its scene or resources.
    /// </summary>
    public const string C_PAUSE = "preview/pause";

    /// <summary>
    /// Resumes automatic simulation of the client's preview.
    /// </summary>
    public const string C_RESUME = "preview/resume";

    /// <summary>
    /// Advances a paused preview by one fixed interval on its owner thread.
    /// </summary>
    public const string C_STEP = "preview/step";
}
