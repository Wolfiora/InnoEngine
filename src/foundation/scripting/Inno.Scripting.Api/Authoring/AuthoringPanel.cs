using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Describes the host-rendered content of a dockable project panel.
/// </summary>
/// <param name="id">
/// Stable panel key.
/// </param>
/// <param name="title">
/// Tab title.
/// </param>
/// <param name="defaultOpen">
/// Visibility before a layout is saved.
/// </param>
/// <param name="labels">
/// Text rows to display in order.
/// </param>
/// <param name="iconID">
/// Optional glyph key for the panel tab.
/// </param>
/// <param name="preview">
/// Optional preview of the selected scene while this panel is open.
/// </param>
/// <param name="references">
/// Optional asset pickers owned by the visible interval.
/// </param>
/// <param name="assetEditorTypeID">
/// Optional native document type displayed for the selection or a referenced asset.
/// </param>
public sealed record AuthoringPanel(
    string id,
    string title,
    bool defaultOpen,
    string[] labels,
    string? iconID = null,
    AuthoringPreview? preview = null,
    AuthoringReference[]? references = null,
    Guid assetEditorTypeID = default
);
