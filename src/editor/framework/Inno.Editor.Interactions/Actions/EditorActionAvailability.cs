using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Reports a read-only action check; availability never means an operation has executed.
/// </summary>
public readonly record struct EditorActionAvailability
{
    private readonly EditorActionStatus? m_status;
    private readonly string? m_reason;

    /// <summary>
    /// Creates a refusal with a specific action status and a reason for the caller.
    /// </summary>
    /// <param name="status">
    /// A status other than Succeeded or Running.
    /// </param>
    /// <param name="reason">
    /// The reason that the action cannot execute.
    /// </param>
    /// <returns>
    /// An availability that refuses execution with the supplied status and reason.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The status is not a refusal.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The reason is blank.
    /// </exception>
    public static EditorActionAvailability Refused(
        EditorActionStatus status,
        string reason
    ) {
        if (status is EditorActionStatus.Succeeded or EditorActionStatus.Running)
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new EditorActionAvailability(status, reason);
    }

    internal EditorActionAvailability(
        EditorActionStatus status,
        string reason
    ) {
        m_status = status;
        m_reason = reason;
    }

    /// <summary>
    /// Gets an availability that allows execution.
    /// </summary>
    public static EditorActionAvailability available => new(EditorActionStatus.Succeeded, string.Empty);

    /// <summary>
    /// Gets whether the action can execute against the checked generation and targets.
    /// </summary>
    public bool canExecute => status == EditorActionStatus.Succeeded;

    /// <summary>
    /// Gets Succeeded for availability, or the precise rejection category.
    /// </summary>
    public EditorActionStatus status => m_status ?? EditorActionStatus.Unavailable;

    /// <summary>
    /// Gets the rejection reason, or an empty string when available.
    /// </summary>
    public string reason => m_reason ?? "The action has not been checked.";

    /// <summary>
    /// Creates an availability that refuses execution with an explicit reason shared by every client.
    /// </summary>
    /// <param name="reason">
    /// The concise refusal reason reported to presentation and automation clients.
    /// </param>
    /// <returns>
    /// An Unavailable result carrying <paramref name="reason"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="reason"/> is empty.
    /// </exception>
    public static EditorActionAvailability Unavailable(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new EditorActionAvailability(EditorActionStatus.Unavailable, reason);
    }
}
