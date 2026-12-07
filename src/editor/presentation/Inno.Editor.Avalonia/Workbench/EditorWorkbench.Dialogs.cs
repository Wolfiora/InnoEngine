using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private Window? m_activeDialog;

    private Window? dialogOwner
        => m_activeDialog is null && TopLevel.GetTopLevel(this) is Window { IsVisible: true } owner ? owner : null;

    private async Task ShowDialogAsync(
        Window dialog,
        Window owner,
        Action complete,
        Action? fail = null
    ) {
        m_activeDialog = dialog;
        try
        {
            // Keep the owner window's remembered focus outside collectible views while a dialog is active.
            MoveFocusOutsidePluginPanel();
            await dialog.ShowDialog(owner);
        }
        catch (InvalidOperationException exception)
        {
            fail?.Invoke();
            Status.Text = exception.Message;
        }
        finally
        {
            m_activeDialog = null;
            complete();
        }
    }
}
