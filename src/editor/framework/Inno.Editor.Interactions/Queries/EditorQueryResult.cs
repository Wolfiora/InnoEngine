using System;
using System.Threading.Tasks;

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

    /// <summary>
    /// Gets the final detached result when a worker is still producing the requested snapshot.
    /// </summary>
    public Task<EditorQueryResult>? completion { get; private init; }

    internal static EditorQueryResult FromTask<T>(Task<T> task)
    {
        if (task.IsCompletedSuccessfully) return Success(task.Result, typeof(T));
        return new EditorQueryResult(EditorActionStatus.Running, string.Empty, null, null) { completion = CompleteAsync(task) };
    }

    internal static EditorQueryResult Success(
        object? value,
        Type valueType
    ) => new(EditorActionStatus.Succeeded, string.Empty, value, valueType);

    internal static EditorQueryResult Failure(
        EditorActionStatus status,
        string message
    ) => new(status, message, null, null);

    private static async Task<EditorQueryResult> CompleteAsync<T>(Task<T> task)
    {
        try
        {
            return Success(await task.ConfigureAwait(false), typeof(T));
        }
        catch (OperationCanceledException)
        {
            return Failure(EditorActionStatus.Canceled, "The snapshot was canceled.");
        }
        catch (ArgumentException error)
        {
            return Failure(EditorActionStatus.InvalidArguments, error.Message);
        }
        catch (Exception error)
        {
            return Failure(EditorActionStatus.Unavailable, error.Message);
        }
    }
}
