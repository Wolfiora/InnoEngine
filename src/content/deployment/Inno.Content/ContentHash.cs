using System;

namespace Inno.Content;

internal readonly struct ContentHash
{
    internal ContentHash(string value)
    {
        if (value is not { Length: 64 })
        {
            throw new ArgumentException("Content identity requires a SHA-256 value.", nameof(value));
        }
        foreach (char character in value)
        {
            if (!Uri.IsHexDigit(character))
            {
                throw new ArgumentException("Content identity requires hexadecimal digits.", nameof(value));
            }
        }
        this.value = value.ToUpperInvariant();
    }

    internal string value { get; }
}
