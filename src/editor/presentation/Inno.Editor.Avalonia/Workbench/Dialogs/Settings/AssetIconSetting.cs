using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Settings;

namespace Inno.Editor.Avalonia;

[EditorSettingPath(C_PATH)]
internal sealed class AssetIconSetting : EditorSetting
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

    internal static void Set(
        EditorSettingObject value,
        Dictionary<Guid, string> overrides,
        Guid id,
        string? iconID
    ) {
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

    internal static Dictionary<Guid, string> Read(EditorSettingObject value)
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
