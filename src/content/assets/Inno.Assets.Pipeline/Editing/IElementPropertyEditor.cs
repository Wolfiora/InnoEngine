using System;
using System.Collections.Generic;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Presents detached fields in Edit, Play and Pause. Only explicit interactions can propose replacements.
/// The editor checks the proposal against the exact owner and captured values before applying it.
/// </summary>
public interface IElementPropertyEditor
{
    /// <summary>
    /// Gets the concrete scene element types presented by this editor.
    /// </summary>
    IReadOnlyList<Type> elementTypes { get; }

    /// <summary>
    /// Builds controls from the current selection without restoring a live object.
    /// </summary>
    /// <param name="fields">
    /// Fields captured on first input, held stable throughout a drag.
    /// </param>
    /// <param name="mode">
    /// Current presentation mode. Choose controls per mode and check each field's write permission.
    /// </param>
    /// <param name="input">
    /// One interaction or an empty request for display.
    /// </param>
    /// <returns>
    /// Neutral controls and optional absolute field replacements for this interaction.
    /// </returns>
    AssetEditorPage Edit(
        IReadOnlyList<ElementEditorProperty> fields,
        ElementEditorMode mode,
        AssetEditorInput input
    );
}

/// <summary>
/// Describes one field of the selected owner. Null JSON indicates an unavailable value.
/// </summary>
/// <param name="name">
/// Declared field name.
/// </param>
/// <param name="json">
/// Captured structured value.
/// </param>
/// <param name="canWrite">
/// Whether the current mode and declaration admit edits.
/// </param>
/// <param name="reason">
/// Why a value or write is unavailable.
/// </param>
public sealed record ElementEditorProperty(
    string name,
    string? json,
    bool canWrite,
    string reason
);
