using System;

namespace Inno.Scene.Layers;

internal readonly struct GameLayerName
{
    internal GameLayerName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string normalized = name.Trim();
        if (normalized.Contains('\r') || normalized.Contains('\n'))
        {
            throw new ArgumentException("GameLayer names cannot contain line breaks.", nameof(name));
        }
        this.value = normalized;
    }

    internal string value { get; }
}
