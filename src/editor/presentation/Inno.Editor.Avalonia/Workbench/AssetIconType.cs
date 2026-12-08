using System;

namespace Inno.Editor.Avalonia;

internal readonly record struct AssetIconType(
    Guid id,
    string name,
    string fullName,
    string defaultIconID
);
