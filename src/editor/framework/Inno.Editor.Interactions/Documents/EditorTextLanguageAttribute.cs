using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Declares the stable language identifier supplied by an Editor module.
/// </summary>
/// <param name="languageID">
/// The explicit identifier in text document snapshots.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EditorTextLanguageAttribute(string languageID) : Attribute
{
    /// <summary>
    /// Gets the stable language identifier.
    /// </summary>
    public string languageID { get; } = languageID;
}
