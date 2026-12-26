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
    /// <param name="context">
    /// One synchronous inspection. Read the captured properties and declare controls in display order.
    /// </param>
    void Edit(InspectorContext context);
}

/// <summary>
/// Describes one field of the selected owner. Null JSON indicates an unavailable value.
/// </summary>
/// <param name="name">
/// Declared field name.
/// </param>
/// <param name="label">
/// Display label supplied by the inspection schema.
/// </param>
/// <param name="json">
/// Captured structured value.
/// </param>
/// <param name="isVisible">
/// Whether a bound control is presented for this sample.
/// </param>
/// <param name="isInteger">
/// Whether numeric controls should snap to integral values.
/// </param>
/// <param name="canWrite">
/// Whether the current mode and declaration admit edits.
/// </param>
/// <param name="reason">
/// Why a value or write is unavailable.
/// </param>
public sealed record ElementEditorProperty(
    string name,
    string label,
    string? json,
    bool isVisible,
    bool isInteger,
    bool canWrite,
    string reason
);
