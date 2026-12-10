using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private Window? m_activeDialog;

    private Window? dialogOwner
        => m_activeDialog is null && TopLevel.GetTopLevel(this) is Window { IsVisible: true } owner ? owner : null;

    private void ShowWorkspaceWindow(
        Window dialog,
        Window owner,
        bool modal,
        Action complete,
        Action? fail = null
    ) {
        if (modal)
        {
            _ = ShowDialogAsync(dialog, owner, complete, fail);
            return;
        }
        dialog.Closed += OnClosed;
        try
        {
            PrepareWorkspaceWindow(dialog);
            dialog.Show(owner);
        }
        catch (InvalidOperationException exception)
        {
            fail?.Invoke();
            dialog.Close();
            OnClosed(null, EventArgs.Empty);
            Status.Text = exception.Message;
        }

        void OnClosed(
            object? sender,
            EventArgs args
        ) {
            dialog.Closed -= OnClosed;
            complete();
        }
    }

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
            PrepareWorkspaceWindow(dialog);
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

    private void PrepareWorkspaceWindow(Window dialog)
    {
        if (dialog.Content is Control content)
        {
            dialog.Content = null;
            dialog.Content = m_presentation.zoom.Wrap(content);
        }
        m_presentation.zoom.Attach(dialog);
    }
}
