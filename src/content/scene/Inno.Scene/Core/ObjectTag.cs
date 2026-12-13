using System;

namespace Inno.Scene;

internal readonly struct ObjectTag
{
    internal ObjectTag(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        this.value = value.Trim();
    }

    internal string value { get; }
}
