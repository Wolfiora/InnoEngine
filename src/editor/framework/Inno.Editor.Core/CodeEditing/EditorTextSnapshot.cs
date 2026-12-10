using System;

namespace Inno.Editor.Core;

/// <summary>
/// Represents detached text and edit state for one revision of an open Editor document.
/// </summary>
/// <param name="documentID">
/// The identity assigned by the shared Editor document service.
/// </param>
/// <param name="revision">
/// The revision checked before a replacement is accepted by its document owner.
/// </param>
/// <param name="languageID">
/// The stable identifier used to select the language provider, not its display name.
/// An empty or unregistered identifier selects plain text.
/// </param>
/// <param name="assetPath">
/// The authoritative mounted path of the source.
/// </param>
/// <param name="text">
/// The current draft contents.
/// </param>
/// <param name="isReadOnly">
/// Whether this source prevents edits.
/// </param>
/// <param name="isDirty">
/// Whether the draft differs from its saved baseline.
/// </param>
/// <param name="message">
/// An outstanding document error or conflict, or an empty string.
/// </param>
public sealed record EditorTextSnapshot(
    Guid documentID,
    Guid revision,
    string languageID,
    string assetPath,
    string text,
    bool isReadOnly,
    bool isDirty,
    string message
);
