using Inno.Editor.Core;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.console")]
internal sealed class AvaloniaConsoleSource : EditorModule
{
    private IEditorConsole m_console = null!;
    internal EditorConsoleSnapshot Capture() => m_console.Capture();

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_console = context.services.Get<IEditorConsole>();
    }
}
