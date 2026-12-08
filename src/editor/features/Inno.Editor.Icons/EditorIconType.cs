using System;

namespace Inno.Editor.Icons;

/// <summary>
/// Describes a type whose icon can be customized in the current project.
/// </summary>
/// <param name="id">
/// The stable type identity used by project settings.
/// </param>
/// <param name="name">
/// The type name used as the default setting label.
/// </param>
/// <param name="fullName">
/// The qualified type name used to distinguish matching labels.
/// </param>
/// <param name="defaultIconID">
/// The icon ID provided by the type or its built-in fallback.
/// </param>
public readonly record struct EditorIconType(
    Guid id,
    string name,
    string fullName,
    string defaultIconID
);
