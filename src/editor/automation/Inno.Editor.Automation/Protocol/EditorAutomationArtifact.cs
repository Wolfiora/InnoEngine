namespace Inno.Editor.Automation;

/// <summary>
/// Describes an action's encoded output, optionally carrying data in the original bounded reply.
/// </summary>
/// <param name="mediaType">
/// Media type of the original bytes.
/// </param>
/// <param name="byteCount">
/// Original length whether or not bytes are included.
/// </param>
/// <param name="base64">
/// Encoded bytes within the reply budget, or null when omitted.
/// </param>
public sealed record EditorAutomationArtifact(
    string mediaType,
    int byteCount,
    string? base64
) {
    /// <summary>
    /// Gets or sets the inline availability of the artifact bytes.
    /// </summary>
    public EditorAutomationArtifactDisposition disposition { get; init; } = new EditorAutomationArtifactDisposition.InlineAvailable();
}
