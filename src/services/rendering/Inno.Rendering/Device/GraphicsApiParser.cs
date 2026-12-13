using System;

namespace Inno.Rendering;

/// <summary>
/// Reads portable graphics API identifiers from deployment and configuration text.
/// </summary>
public readonly struct GraphicsApiParser
{
    /// <summary>
    /// Parses an open backend identity without consulting a closed engine-side backend list.
    /// </summary>
    /// <param name="value">
    /// The exact stable backend identity.
    /// </param>
    /// <param name="api">
    /// The parsed value, or default when parsing fails.
    /// </param>
    /// <returns>
    /// True when the identifier is portable and nonempty.
    /// </returns>
    public bool TryParse(
        string? value,
        out GraphicsApi api
    ) {
        api = default;
        if (!IsPortableIdentifier(value))
        {
            return false;
        }
        api = new GraphicsApi(value!);
        return true;
    }

    internal bool IsPortableIdentifier(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate) || !char.IsAsciiLetterOrDigit(candidate[0]))
        {
            return false;
        }
        foreach (char character in candidate)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'))
            {
                return false;
            }
        }
        return true;
    }
}
