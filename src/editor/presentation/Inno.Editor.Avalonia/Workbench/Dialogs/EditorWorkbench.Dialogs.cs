using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

using DockSide = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private Window? m_activeDialog;

    private Window? dialogOwner
        => m_activeDialog is null && TopLevel.GetTopLevel(this) is Window { IsVisible: true } owner ? owner : null;

    private void ShowItemDialog(
        Window dialog,
        Window owner
    ) {
        if (m_activeDialog is null)
        {
            ShowWorkspaceWindow(dialog, owner, true, static () => {});
        }
    }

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
            var title = new TextBlock
            {
                Text = dialog.Title,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(12, 0, 8, 0)
            };
            var close = new Button { Width = 30, Height = 28 };
            close.Classes.Add("toolbar");
            close.Classes.Add("icon");
            var icon = new Path { Data = Geometry.Parse("M 3 3 L 13 13 M 13 3 L 3 13") };
            icon.Classes.Add("window-control-icon");
            close.Content = icon;
            AutomationProperties.SetName(close, "Close");
            close.Click += (
                _,
                _
            ) => dialog.Close();
            var header = new DockPanel { Height = 32 };
            header[!Panel.BackgroundProperty] = new DynamicResourceExtension("EditorTitleToolbarBrush");
            DockPanel.SetDock(close, DockSide.Right);
            header.Children.Add(close);
            header.Children.Add(title);
            header.PointerPressed += (
                _,
                args
            ) =>
            {
                if (args.GetCurrentPoint(header).Properties.IsLeftButtonPressed && args.Source != close && !close.IsPointerOver)
                {
                    dialog.BeginMoveDrag(args);
                }
            };
            var body = new DockPanel();
            DockPanel.SetDock(header, DockSide.Top);
            body.Children.Add(header);
            dialog.Content = null;
            body.Children.Add(content);
            dialog.WindowDecorations = WindowDecorations.BorderOnly;
            dialog.Content = m_presentation.zoom.Wrap(body);
        }
        m_presentation.zoom.Attach(dialog);
    }
}
