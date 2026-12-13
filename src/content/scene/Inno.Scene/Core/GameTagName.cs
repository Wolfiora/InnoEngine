using System;

namespace Inno.Scene;

internal readonly struct GameTagName
{
    internal GameTagName(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        string normalized = tag.Trim();
        if (normalized.Contains('\r') || normalized.Contains('\n'))
        {
            throw new ArgumentException("Tags cannot contain line breaks.", nameof(tag));
        }
        this.value = normalized;
    }

    internal string value { get; }
}
