using System;
using System.IO;

namespace Inno.Integration.BrowserWasm32.Build;

internal sealed class BrowserWasm32NativeLayout
{
    internal string? Map(
        string component,
        string relative,
        string target
    ) {
        if (relative.Split(Path.DirectorySeparatorChar)[0] == "Link")
        {
            return null;
        }
        if (component == "bgfx-tools")
        {
            return relative.StartsWith("includes" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                   ? Path.Combine("bgfx", relative)
                   : Path.Combine("bgfx", target, "tools", relative);
        }
        return Path.Combine(component, target, relative);
    }
}
