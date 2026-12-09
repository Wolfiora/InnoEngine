using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Inno.Editor.Avalonia;

internal static class EditorBranding
{
    private static readonly Uri LOGO = new("avares://Inno.Editor.Avalonia/Branding/logo.png");

    internal static WindowIcon LoadIcon()
    {
        using Stream image = AssetLoader.Open(LOGO);
        return new WindowIcon(image);
    }
}
