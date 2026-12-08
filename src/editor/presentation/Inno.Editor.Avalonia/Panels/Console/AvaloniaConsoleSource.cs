using Inno.Editor.Core;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.console")]
internal sealed class AvaloniaConsoleSource(IEditorConsole console) : EditorModule
{
    internal EditorConsoleSnapshot Capture() => console.Capture();
}
