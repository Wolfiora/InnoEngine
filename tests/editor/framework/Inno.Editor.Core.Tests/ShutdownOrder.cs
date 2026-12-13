using System.Collections.Generic;

namespace Inno.Editor.Core.Tests;

internal sealed class ShutdownOrder
{
    private ShutdownOrder() {}

    internal static List<string> events { get; } = [];
}
