using System;
using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Defines how long the code editor waits after an edit before refreshing semantic analysis.
/// </summary>
[EditorSettingPath(PATH)]
public sealed class CodeAnalysisDelaySetting : EditorSetting
{
    internal const string PATH = "Editor/Code Editor/Analysis Delay (ms)";

    /// <summary>
    /// The default idle delay in milliseconds.
    /// </summary>
    public const int DEFAULT_DELAY = 400;

    /// <summary>
    /// The longest idle delay in milliseconds.
    /// </summary>
    public const int LIMIT = 3000;

    /// <inheritdoc/>
    public override EditorSettingObject defaultValue
    {
        get
        {
            var result = new EditorSettingObject();
            Set(result, DEFAULT_DELAY);
            return result;
        }
    }

    /// <inheritdoc/>
    public override string section => "Analysis";

    /// <inheritdoc/>
    public override string description => "Idle time before refreshing code diagnostics and semantic highlighting.";

    /// <summary>
    /// Reads the effective delay in milliseconds from the editor settings.
    /// </summary>
    /// <param name="settings">
    /// The active editor settings, or null when settings are unavailable.
    /// </param>
    /// <returns>
    /// The effective analysis delay in milliseconds.
    /// </returns>
    public static int Get(EditorSettings? settings) => settings is null ? DEFAULT_DELAY : Get(settings.Get(PATH));

    /// <summary>
    /// Reads the delay from an isolated settings value.
    /// </summary>
    /// <param name="setting">
    /// The value to read.
    /// </param>
    /// <returns>
    /// The analysis delay in milliseconds.
    /// </returns>
    public static int Get(EditorSettingObject setting) => Math.Clamp(setting.GetAsInt32("value", DEFAULT_DELAY), 0, LIMIT);

    /// <summary>
    /// Sets the idle analysis delay in a staged settings value.
    /// </summary>
    /// <param name="setting">
    /// The staged value.
    /// </param>
    /// <param name="milliseconds">
    /// The idle delay in milliseconds.
    /// </param>
    public static void Set(
        EditorSettingObject setting,
        int milliseconds
    ) => setting.SetAsInt32("value", Math.Clamp(milliseconds, 0, LIMIT));
}
