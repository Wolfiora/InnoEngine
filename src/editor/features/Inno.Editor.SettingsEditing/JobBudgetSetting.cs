using System;
using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Stores the Editor's compute policy and the last custom limit as one reversible preference.
/// </summary>
[EditorSettingPath(PATH)]
public sealed class JobBudgetSetting : EditorSetting
{
    internal const string PATH = "Editor/Resources/Compute Budget";

    /// <inheritdoc/>
    public override EditorSettingObject defaultValue
    {
        get
        {
            var result = new EditorSettingObject();
            Set(result, JobBudgetMode.Automatic, 1);
            return result;
        }
    }

    /// <inheritdoc/>
    public override string section => "Jobs";

    /// <inheritdoc/>
    public override string description => "Limits concurrent frame work, background computation and script compilation.";

    /// <summary>
    /// Reads the selected policy and the stored custom limit independently of this machine's capacity.
    /// </summary>
    /// <param name="setting">
    /// The staged or applied preference.
    /// </param>
    /// <returns>
    /// The policy and positive custom slot count.
    /// </returns>
    public (JobBudgetMode mode, int limit) Get(EditorSettingObject setting)
    {
        JobBudgetMode mode = setting.GetAsString("mode") switch
        {
            nameof(JobBudgetMode.EnergySaving) => JobBudgetMode.EnergySaving,
            nameof(JobBudgetMode.Custom) => JobBudgetMode.Custom,
            _ => JobBudgetMode.Automatic
        };
        return (mode, Math.Max(1, setting.GetAsInt32("limit", 1)));
    }

    /// <summary>
    /// Updates the draft without changing running work.
    /// </summary>
    /// <param name="setting">
    /// The isolated preference to edit.
    /// </param>
    /// <param name="mode">
    /// The method for sizing the compute budget.
    /// </param>
    /// <param name="limit">
    /// The requested custom slot count, retained across mode changes.
    /// </param>
    public void Set(
        EditorSettingObject setting,
        JobBudgetMode mode,
        int limit
    ) {
        setting.SetAsString("mode", mode.ToString());
        setting.SetAsInt32("limit", Math.Max(1, limit));
    }

    /// <summary>
    /// Resolves the preference against the automatic capacity of the current host.
    /// </summary>
    /// <param name="setting">
    /// The staged or applied preference.
    /// </param>
    /// <param name="capacity">
    /// The automatic compute capacity reported by Jobs.
    /// </param>
    /// <param name="maximum">
    /// The largest custom grant allowed by the host.
    /// </param>
    /// <returns>
    /// The effective concurrency limit in compute slots.
    /// </returns>
    public int Resolve(
        EditorSettingObject setting,
        int capacity,
        int maximum
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, capacity);
        (JobBudgetMode mode, int limit) = Get(setting);
        return mode switch
        {
            JobBudgetMode.EnergySaving => Math.Max(1, capacity / 2),
            JobBudgetMode.Custom => Math.Min(limit, maximum),
            _ => capacity
        };
    }
}
