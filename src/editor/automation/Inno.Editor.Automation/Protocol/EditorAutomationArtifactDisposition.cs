using System.Text.Json.Serialization;

namespace Inno.Editor.Automation;

/// <summary>
/// Describes whether an artifact is available inline or its bytes were omitted.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(EditorAutomationArtifactDisposition.InlineAvailable), "InlineAvailable")]
[JsonDerivedType(typeof(EditorAutomationArtifactDisposition.Omitted), "Omitted")]
public abstract record EditorAutomationArtifactDisposition
{
    private EditorAutomationArtifactDisposition() {}

    /// <summary>
    /// The artifact bytes are available inline in the response.
    /// </summary>
    public sealed record InlineAvailable() : EditorAutomationArtifactDisposition;

    /// <summary>
    /// The artifact bytes were omitted for the specified reason.
    /// </summary>
    /// <param name="reason">
    /// The reason the bytes are omitted.
    /// </param>
    public sealed record Omitted(EditorAutomationArtifactOmissionReason reason) : EditorAutomationArtifactDisposition;
}

/// <summary>
/// Specifies why an artifact's inline bytes were omitted.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<EditorAutomationArtifactOmissionReason>))]
public enum EditorAutomationArtifactOmissionReason
{
    /// <summary>
    /// The inline artifact quota was exhausted.
    /// </summary>
    QuotaExhausted,
    /// <summary>
    /// The retained artifact bytes expired.
    /// </summary>
    Expired,
    /// <summary>
    /// The artifact media type is not supported for inline delivery.
    /// </summary>
    UnsupportedFormat,
    /// <summary>
    /// The artifact bytes could not be read or retained.
    /// </summary>
    ReadFailure
}
