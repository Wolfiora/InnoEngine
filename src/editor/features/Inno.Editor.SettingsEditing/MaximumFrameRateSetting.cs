using System;
using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Defines the optional Editor frame-rate limit.
/// </summary>
[EditorSettingPath(C_PATH, order: 20)]
public sealed class MaximumFrameRateSetting : EditorSetting
{
    internal const string C_PATH = "Editor/Rendering/Maximum Frame Rate";

    /// <summary>
    /// The highest configurable Editor frame rate.
    /// </summary>
    public const int C_LIMIT = 1000;

    /// <summary>
    /// Gets a new value initialized to this setting's canonical default state.
    /// </summary>
    public override EditorSettingObject defaultValue
    {
        get
        {
            var result = new EditorSettingObject();
            Set(result, 0);
            return result;
        }
    }

    /// <summary>
    /// Gets the presentation section that groups this setting.
    /// </summary>
    public override string section => "Frame Rate";

    /// <summary>
    /// Gets the user-facing explanation of this feature or setting.
    /// </summary>
    public override string description => "Software frame-rate limit. Zero means Unlimited. Fixed-step simulation is unaffected.";

    /// <summary>
    /// Gets the frame-rate limit from a settings value.
    /// </summary>
    /// <param name="setting">
    /// The value to read.
    /// </param>
    /// <returns>
    /// The limit in frames per second, or zero for unlimited.
    /// </returns>
    public static int Get(EditorSettingObject setting) => Math.Clamp(setting.GetAsInt32("value", 0), 0, C_LIMIT);

    /// <summary>
    /// Sets the frame-rate limit in a staged settings value.
    /// </summary>
    /// <param name="setting">
    /// The staged value.
    /// </param>
    /// <param name="rate">
    /// The limit in frames per second, or zero for unlimited.
    /// </param>
    public static void Set(
        EditorSettingObject setting,
        int rate
    ) => setting.SetAsInt32("value", Math.Clamp(rate, 0, C_LIMIT));
}
