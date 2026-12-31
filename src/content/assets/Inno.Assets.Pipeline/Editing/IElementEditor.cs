using System.Collections.Generic;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Presents a detached scene element or project setting without transferring worker types to the host.
/// Declare each concrete target with <see cref="ElementEditorAttribute"/>.
/// </summary>
public interface IElementEditor
{
    /// <summary>
    /// Gets the settings paths provided by this contribution. Scene inspectors leave this empty.
    /// </summary>
    IReadOnlyList<string> sections => [];

    /// <summary>
    /// Gets whether this scene contribution replaces the default Inspector.
    /// Return false for viewport-only tools.
    /// </summary>
    bool presentsInspector => true;

    /// <summary>
    /// Presents one snapshot and handles at most one interaction.
    /// </summary>
    /// <param name="frame">
    /// Current host input and scoped references.
    /// </param>
    /// <param name="element">
    /// Detached instance, valid only for this call.
    /// </param>
    /// <returns>
    /// Presentation and optional replacement from <see cref="AssetEditorFrame.EncodeElement"/>.
    /// </returns>
    AssetEditorPage Edit(
        AssetEditorFrame frame,
        object element
    );
}
