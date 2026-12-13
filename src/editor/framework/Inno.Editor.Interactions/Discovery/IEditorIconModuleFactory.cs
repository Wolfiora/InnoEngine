using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Creates host-owned configurable glyph bindings for detached project declarations.
/// </summary>
public interface IEditorIconModuleFactory
{
    /// <summary>
    /// Creates an inactive configuration owner.
    /// </summary>
    /// <param name="typeID">
    /// Stable target identity.
    /// </param>
    /// <param name="id">
    /// Namespaced glyph key.
    /// </param>
    /// <param name="text">
    /// Text displayed in the authoring font.
    /// </param>
    /// <param name="version">
    /// Version of this declaration.
    /// </param>
    /// <returns>
    /// A module whose lifetime belongs to the extension catalog.
    /// </returns>
    EditorModule CreateIconModule(
        Guid typeID,
        string id,
        string text,
        int version
    );
}
