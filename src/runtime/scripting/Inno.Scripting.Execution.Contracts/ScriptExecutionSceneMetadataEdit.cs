using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

/// <summary>
/// One replacement of an exact target's built-in metadata.
/// </summary>
/// <param name="target">
/// The exact scene or GameObject in the addressed generation.
/// </param>
/// <param name="change">
/// The expected and replacement metadata.
/// </param>
public readonly record struct ScriptExecutionSceneMetadataEdit(
    ScriptExecutionSceneTarget target,
    ScriptExecutionSceneMetadataChange change
);

/// <summary>
/// The expected and replacement values of the addressed built-in metadata fields.
/// </summary>
/// <param name="beforeTag">
/// The expected tag, or null if the tag is not addressed.
/// </param>
/// <param name="afterTag">
/// The replacement tag, or null if the tag is not addressed.
/// </param>
/// <param name="beforeLayer">
/// The expected layer slot, or null if the layer is not addressed.
/// </param>
/// <param name="afterLayer">
/// The replacement layer slot, or null if the layer is not addressed.
/// </param>
/// <param name="beforeName">
/// The expected display name, or null if the name is not addressed.
/// </param>
/// <param name="afterName">
/// The replacement display name, or null if the name is not addressed.
/// </param>
/// <param name="activation">
/// Optional expected and replacement activation of the same GameObject.
/// </param>
public readonly record struct ScriptExecutionSceneMetadataChange(
    string? beforeTag,
    string? afterTag,
    int? beforeLayer,
    int? afterLayer,
    string? beforeName = null,
    string? afterName = null,
    ScriptExecutionSceneEnabledChange? activation = null
) {
    /// <summary>
    /// Limits the size of a Play metadata assignment.
    /// </summary>
    public const int TAG_LIMIT = 4 * 1024;

    /// <summary>
    /// Limits the size of a Play display name.
    /// </summary>
    public const int NAME_LIMIT = 512;

    /// <summary>
    /// Gets whether at least one field is addressed and each included field has bounded values.
    /// </summary>
    [JsonIgnore]
    public bool isValid
        => (beforeTag is not null || beforeLayer.HasValue || beforeName is not null)
           && (beforeTag is null && afterTag is null || IsTag(beforeTag) && IsTag(afterTag))
           && (beforeLayer is null && afterLayer is null || beforeLayer is >= 0 && afterLayer is >= 0)
           && (beforeName is null && afterName is null
               || beforeName is { Length: <= NAME_LIMIT } && afterName is { Length: <= NAME_LIMIT });

    /// <summary>
    /// Gets whether any addressed value would change.
    /// </summary>
    [JsonIgnore]
    public bool isChange
        => beforeTag != afterTag || beforeLayer != afterLayer || beforeName != afterName
           || activation is { } flag && flag.before != flag.after;

    internal static bool IsTag(string? value)
        => value is { Length: > 0 and <= TAG_LIMIT }
           && !char.IsWhiteSpace(value[0]) && !char.IsWhiteSpace(value[^1]);
}
