using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Inno.Editor.Avalonia;

internal sealed class EditorBranding
{
    private readonly Uri m_logo = new("avares://Inno.Editor.Avalonia/Branding/logo.png");

    internal WindowIcon LoadIcon()
    {
        using Stream image = AssetLoader.Open(m_logo);
        return new WindowIcon(image);
    }
}
