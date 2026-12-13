using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Holds a query snapshot or the structured reason it could not be captured.
/// </summary>
public sealed class EditorQueryResult
{
    internal EditorQueryResult(
        object? value,
        Type valueType
    ) : this(EditorActionStatus.Succeeded, string.Empty, value, valueType) {}

    internal EditorQueryResult(
        EditorActionStatus status,
        string message
    ) : this(status, message, null, null) {}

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
}
