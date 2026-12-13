using System.Globalization;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal readonly struct InspectorColorText
{
    internal string Hex(Color color)
        => color.A == byte.MaxValue
           ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
           : $"#{color.R:X2}{color.G:X2}{color.B:X2}{color.A:X2}";

    internal bool TryParseHex(
        string value,
        byte alpha,
        out Color color
    ) {
        string digits = value.Trim().TrimStart('#');
        if (digits.Length is 6 or 8 && uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint number))
        {
            if (digits.Length == 8)
            {
                alpha = (byte)number;
                number >>= 8;
            }
            color = Color.FromArgb(alpha, (byte)(number >> 16), (byte)(number >> 8), (byte)number);
            return true;
        }
        color = default;
        return false;
    }
}
