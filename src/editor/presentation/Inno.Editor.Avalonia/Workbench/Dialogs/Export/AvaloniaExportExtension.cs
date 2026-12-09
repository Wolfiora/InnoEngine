using Inno.Editor.Exporting;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorModal("workspace.export", "Export", order: 10)]
internal sealed class AvaloniaExportExtension(ExportWindowModule module) : AvaloniaWindowExtension
{
    /// <inheritdoc/>
    public override bool isVisible => module.isPluginVisible || module.isGameVisible || module.isGameProgressVisible;

    internal override WindowSession? Open(EditorWorkbench workbench)
    {
        if (!isVisible)
        {
            return null;
        }
        bool plugin = module.isPluginVisible;
        var window = new AvaloniaExportWindow(module, plugin, workbench.Enqueue);
        return new WindowSession(window, Advance, Close, window.Retire);

        bool Advance()
        {
            if (window.isSuperseded)
            {
                return false;
            }
            window.Refresh();
            return true;
        }

        void Close()
        {
            if (plugin)
            {
                module.ClosePlugin();
            }
            else
            {
                module.CloseGame();
            }
        }
    }
}
