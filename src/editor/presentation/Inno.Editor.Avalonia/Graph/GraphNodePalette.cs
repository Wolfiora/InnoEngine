using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Inno.Editor.Avalonia;

internal readonly struct GraphNodePalette
{
    internal IBrush NodeAccent(
        string key,
        uint? color = null
    ) => new ImmutableSolidColorBrush(NodeColor(key, color), 0.31);

    internal Color NodeColor(
        string key,
        uint? color
    ) {
        if (color is { } packed)
        {
            return Color.FromUInt32(packed);
        }
        // The default hue stays stable when the workspace or process is reopened.
        uint hash = 2_166_136_261;
        foreach (char character in key)
        {
            hash = unchecked((hash ^ character) * 16_777_619);
        }
        return new HslColor(1, hash % 360, 0.64, 0.50).ToRgb();
    }
}
