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
    /// Creates an availability that allows execution.
    /// </summary>
    public EditorActionAvailability()
        : this(EditorActionStatus.Succeeded, string.Empty) {}

    /// <summary>
    /// Creates an availability that refuses execution with an explicit reason shared by every client.
    /// </summary>
    /// <param name="reason">
    /// The concise refusal reason reported to presentation and automation clients.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="reason"/> is empty.
    /// </exception>
    public EditorActionAvailability(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        this = new EditorActionAvailability(EditorActionStatus.Unavailable, reason);
    }

    internal EditorActionAvailability(
        EditorActionStatus status,
        string reason
    ) {
        m_status = status;
        m_reason = reason;
    }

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
}
