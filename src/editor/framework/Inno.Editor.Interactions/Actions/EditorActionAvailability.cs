namespace Inno.Editor.Interactions;

/// <summary>
/// Reports a read-only action check; availability never means an operation has executed.
/// </summary>
public readonly record struct EditorActionAvailability
{
    private readonly EditorActionStatus? m_status;
    private readonly string? m_reason;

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
