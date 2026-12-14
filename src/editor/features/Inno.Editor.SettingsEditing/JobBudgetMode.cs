namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Selects how the Editor sizes its shared compute budget.
/// </summary>
public enum JobBudgetMode
{
    /// <summary>
    /// Use the capacity detected by Jobs.
    /// </summary>
    Automatic,
    /// <summary>
    /// Use half the automatic capacity, with at least one slot.
    /// </summary>
    EnergySaving,
    /// <summary>
    /// Use the requested number of slots within the host limit.
    /// </summary>
    Custom
}
