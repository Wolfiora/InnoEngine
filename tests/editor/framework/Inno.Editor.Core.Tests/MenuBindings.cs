using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorMenu("tests.menu", "tests/menu", "Tools/Create/Asset", order: 100)]
public sealed class MenuBindings
{
    public MenuBindings()
    {
        throw new InvalidOperationException("Presentation declarations must not be instantiated.");
    }
}
