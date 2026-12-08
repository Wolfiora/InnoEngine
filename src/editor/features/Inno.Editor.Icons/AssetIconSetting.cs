using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Settings;

namespace Inno.Editor.Icons;

/// <summary>
/// Stores a project's type icon overrides by stable type identity.
/// </summary>
[EditorSettingPath(C_PATH)]
public sealed class AssetIconSetting : EditorSetting
{
    internal const string C_PATH = "Editor/Appearance/Asset Icons/Icons";

    private const string C_OVERRIDES = "overrides";

    /// <inheritdoc/>
    public override EditorSettingObject defaultValue
    {
        get
        {
            var value = new EditorSettingObject();
            value.SetAsStringArray(C_OVERRIDES, []);
            return value;
        }
    }

    /// <summary>
    /// Edits an icon override in the supplied settings draft.
    /// </summary>
    /// <param name="value">
    /// The current settings draft.
    /// </param>
    /// <param name="id">
    /// The stable type identity represented by the setting.
    /// </param>
    /// <param name="iconID">
    /// The selected icon ID, or null to restore the type default.
    /// </param>
    public static void Set(
        EditorSettingObject value,
        Guid id,
        string? iconID
    ) {
        Dictionary<Guid, string> overrides = ReadOverrides(value);
        if (iconID is not null)
        {
            overrides[id] = iconID;
        }
        else
        {
            _ = overrides.Remove(id);
        }
        value.SetAsStringArray(
            C_OVERRIDES,
            overrides.OrderBy(static pair => pair.Key).Select(static pair => $"{pair.Key:D}={pair.Value}").ToArray()
        );
    }

    /// <summary>
    /// Reads the overrides stored in the supplied settings value.
    /// </summary>
    /// <param name="value">
    /// The current or draft settings value.
    /// </param>
    /// <returns>
    /// Icon IDs keyed by stable type identity.
    /// </returns>
    public static IReadOnlyDictionary<Guid, string> Read(EditorSettingObject value) => ReadOverrides(value);

    private static Dictionary<Guid, string> ReadOverrides(EditorSettingObject value)
    {
        var overrides = new Dictionary<Guid, string>();
        foreach (string? entry in value.GetAsStringArray(C_OVERRIDES))
        {
            if (entry is null)
            {
                continue;
            }
            int separator = entry.IndexOf('=');
            if (separator < 0 || !Guid.TryParseExact(entry.AsSpan(0, separator), "D", out Guid id))
            {
                continue;
            }
            string iconID = entry[(separator + 1)..];
            if (!string.IsNullOrWhiteSpace(iconID))
            {
                overrides[id] = iconID;
            }
        }
        return overrides;
    }
}
