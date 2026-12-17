using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.parameterized-shortcut")]
[EditorShortcut("tests.parameterized-shortcut", "tests/host-shortcut", KeyCode.F10, arguments = typeof(HostShortcutArguments))]
[EditorShortcut("tests.parameterized-shortcut", "tests/parameterized", KeyCode.F9, arguments = typeof(TestShortcutArguments))]
public sealed class ParameterizedShortcutAction(EditorActionProbe probe) : EditorArgumentAction<string>
{
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
    {
        probe.received = context.argument;
        probe.parameterizedCount++;
        return EditorActionResult.Success();
    }
}
