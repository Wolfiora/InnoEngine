using System;

namespace Inno.Editor.Avalonia;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
internal sealed class EditorTypeIconAttribute(
    Type targetType,
    string iconID,
    Type? settingsType = null
) : Attribute
{
    internal Type targetType { get; } = targetType;

    internal string iconID { get; } = iconID;

    internal Type? settingsType { get; } = settingsType;
}
