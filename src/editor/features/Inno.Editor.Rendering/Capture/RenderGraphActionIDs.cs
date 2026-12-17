namespace Inno.Editor.Rendering;

/// <summary>
/// Identifies render graph operations independent of the workspace presentation.
/// </summary>
public static class RenderGraphActionIDs
{
    /// <summary>
    /// Requests a capture of the next final graph built by the Editor rendering host.
    /// </summary>
    public const string CAPTURE = "rendering/capture-graph";

    /// <summary>
    /// Reads the latest completed graph capture.
    /// </summary>
    public const string LATEST_GRAPH_QUERY = "rendering/latest-graph";
}
