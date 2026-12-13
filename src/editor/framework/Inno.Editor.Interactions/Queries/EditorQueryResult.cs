using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Holds a query snapshot or the structured reason it could not be captured.
/// </summary>
public sealed class EditorQueryResult
{
    private EditorQueryResult(
        EditorActionStatus status,
        string message,
        object? value,
        Type? valueType
    ) {
        this.status = status;
        this.message = message;
        this.value = value;
        this.valueType = valueType;
    }

    /// <summary>
    /// Gets whether the snapshot was captured.
    /// </summary>
    public bool succeeded => status == EditorActionStatus.Succeeded;

    /// <summary>
    /// Gets the outcome shared with action rejections.
    /// </summary>
    public EditorActionStatus status { get; }

    /// <summary>
    /// Gets the rejection reason, or an empty string on success.
    /// </summary>
    public string message { get; }

    /// <summary>
    /// Gets the caller-owned snapshot on success.
    /// </summary>
    public object? value { get; }

    /// <summary>
    /// Gets the declared result type on success.
    /// </summary>
    public Type? valueType { get; }

    internal static EditorQueryResult Success(
        object? value,
        Type valueType
    ) => new(EditorActionStatus.Succeeded, string.Empty, value, valueType);

    internal static EditorQueryResult Failure(
        EditorActionStatus status,
        string message
    ) => new(status, message, null, null);
}
