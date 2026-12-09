namespace Inno.Editor.Core;

/// <summary>
/// Identifies a UTF-16 range in a single text revision.
/// </summary>
/// <param name="offset">
/// The zero-based start offset.
/// </param>
/// <param name="length">
/// The number of UTF-16 code units.
/// </param>
public readonly record struct EditorTextRange(
    int offset,
    int length
);
