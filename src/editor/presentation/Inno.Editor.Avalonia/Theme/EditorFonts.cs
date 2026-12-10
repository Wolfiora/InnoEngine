using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal static class EditorFonts
{
    private const string CODE_FONT_FAMILY = "avares://Inno.Editor.Avalonia/Fonts#JetBrains Mono";

    /// <summary>
    /// Gets the shared font family for source text and code signatures.
    /// </summary>
    public static FontFamily code { get; } = new(CODE_FONT_FAMILY);
}
