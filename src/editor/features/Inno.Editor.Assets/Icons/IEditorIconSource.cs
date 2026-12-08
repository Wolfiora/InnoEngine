using System.Collections.Generic;

namespace Inno.Editor.Assets;

/// <summary>
/// Adds font glyphs to the shared Editor icon choices through an active Editor module.
/// </summary>
public interface IEditorIconSource
{
    /// <summary>
    /// Describes the module's icons for the current project assets.
    /// </summary>
    /// <returns>
    /// Stable icon IDs and their glyph definitions. Each icon ID must be unique across active extensions.
    /// </returns>
    /// <remarks>
    /// Called on the Editor owner thread when the asset catalog or extension generation changes.
    /// </remarks>
    IReadOnlyList<EditorIconGlyph> ReadGlyphs();
}
