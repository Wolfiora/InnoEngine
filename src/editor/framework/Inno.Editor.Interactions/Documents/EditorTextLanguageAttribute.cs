using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Registers an Editor text language provider in the active extension generation.
/// </summary>
/// <param name="languageID">
/// The explicit identifier in text document snapshots.
/// </param>
/// <param name="displayName">
/// The human-readable language name used in Editor presentation.
/// </param>
/// <remarks>
/// The attributed class implements <see cref="Inno.Editor.Core.IEditorTextLanguage"/>,
/// <see cref="Inno.Editor.Core.IEditorTextSemanticLanguage"/>, or both.
/// Derive from <see cref="EditorModule"/> and also declare <see cref="EditorModuleAttribute"/>
/// only when the provider needs the Editor module lifecycle.
/// </remarks>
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
