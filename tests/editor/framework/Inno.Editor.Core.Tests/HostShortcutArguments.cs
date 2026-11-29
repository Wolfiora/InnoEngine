using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed class HostShortcutArguments(TestHostService service) : EditorShortcutArguments
{
    public override object? Capture(EditorShortcutContext context) => service is not null ? "host" : null;
}
