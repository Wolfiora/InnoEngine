using System;

namespace Inno.Editor.Avalonia;

internal readonly record struct EditorIconType(
    Guid id,
    string name,
    string fullName,
    string defaultIconID
);
