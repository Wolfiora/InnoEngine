using Inno.Assets;

namespace Inno.Editor.Assets;

/// <summary>
/// Describes the font and text used to display an Editor icon.
/// </summary>
/// <param name="id">
/// A stable, namespaced icon identifier reserved by the contributing extension.
/// </param>
/// <param name="font">
/// A path to a normally imported font. Use <see cref="Inno.Assets.Assets.LocalPath"/> for plugin-owned fonts.
/// </param>
/// <param name="text">
/// The Unicode text to display with the font.
/// </param>
public readonly record struct EditorIconGlyph(
    string id,
    AssetPath font,
    string text
);
