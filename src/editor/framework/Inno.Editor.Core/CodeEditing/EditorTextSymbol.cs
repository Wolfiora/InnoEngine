namespace Inno.Editor.Core;

/// <summary>
/// Describes a source symbol offered for completion and hover.
/// </summary>
/// <param name="name">
/// The identifier or replacement text.
/// </param>
/// <param name="description">
/// The signature or other hover text.
/// </param>
public sealed record EditorTextSymbol(
    string name,
    string description
);
