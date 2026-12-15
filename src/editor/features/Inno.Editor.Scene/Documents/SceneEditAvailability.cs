namespace Inno.Editor.Scene;

/// <summary>
/// Describes whether a captured scene edit can currently be submitted.
/// </summary>
/// <remarks>
/// Availability reserves no authority. Submission checks the captured targets again.
/// </remarks>
public sealed class SceneEditAvailability
{
    internal SceneEditAvailability(SceneEditResult? refusal)
    {
        this.refusal = refusal;
    }

    /// <summary>
    /// Gets whether the current owner permits submission.
    /// </summary>
    public bool canSubmit => refusal is null;

    /// <summary>
    /// Gets the diagnostic outcome for an unavailable edit, or null when available.
    /// </summary>
    public SceneEditResult? refusal { get; }
}
