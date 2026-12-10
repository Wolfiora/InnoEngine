using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Declares the language supplied by an Editor module.
/// </summary>
/// <param name="languageID">
/// The explicit identifier in text document snapshots.
/// </param>
/// <param name="displayName">
/// The human-readable language name used in Editor presentation.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EditorTextLanguageAttribute(
    string languageID,
    string displayName
) : Attribute
{
    /// <summary>
    /// Gets the stable language identifier.
    /// </summary>
    public string languageID { get; } = languageID;

    /// <summary>
    /// Gets the human-readable language name.
    /// </summary>
    public string displayName { get; } = displayName;
}
