using Avalonia.Controls;
using Inno.Editor.Exporting;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private AvaloniaExportWindow? m_exportWindow;
    private ExportWindowModule? m_exportForm;

    private void AdvanceExport()
    {
        _ = m_interactions.TryGetModule(out ExportWindowModule? form);
        if (m_exportWindow is not null && (!ReferenceEquals(form, m_exportForm) || m_exportWindow.isSuperseded))
        {
            m_exportWindow?.Retire();
        }
        if (m_exportWindow is { } current)
        {
            current.Refresh();
            return;
        }
        if (form is not null
            && (form.isPluginVisible || form.isGameVisible || form.isGameProgressVisible)
            && dialogOwner is Window owner
        ) {
            bool plugin = form.isPluginVisible;
            var dialog = new AvaloniaExportWindow(form, plugin, m_pending.Enqueue);
            m_exportForm = form;
            m_exportWindow = dialog;
            _ = ShowDialogAsync(
                dialog,
                owner,
                () =>
                {
                    if (plugin)
                    {
                        form.ClosePlugin();
                    }
                    else
                    {
                        form.CloseGame();
                    }
                    if (ReferenceEquals(dialog, m_exportWindow))
                    {
                        m_exportForm = null;
                        m_exportWindow = null;
                    }
                }
            );
        }
    }
}
