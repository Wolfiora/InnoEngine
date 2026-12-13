using System.Linq;

namespace Inno.Editor.Avalonia;

internal readonly struct ShaderNodeLabels
{
    internal string NodeTitle(string definition)
        => string.Join(
            ' ',
            definition.Split('.')[^1].Split('-').Select(static word => (
                word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..]
            ))
        );
}
