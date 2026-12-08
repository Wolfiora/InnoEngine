using System;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaProgressWindow : Window
{
    private readonly Action<long> m_cancel;
    private EditorModalProgress m_progress;
    private bool m_cancellationQueued;

    internal AvaloniaProgressWindow(Action<long> cancel)
    {
        m_cancel = cancel;
        InitializeComponent();
        CancelOperation.Click += (
            _,
            _
        ) => RequestCancellation();
    }

    /// <inheritdoc/>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.IsProgrammatic && e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined)
        {
            e.Cancel = true;
            RequestCancellation();
        }
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && (e.Key == Key.Escape || e.Key == Key.W && e.KeyModifiers == KeyModifiers.Meta))
        {
            e.Handled = true;
            RequestCancellation();
        }
    }

    internal void Refresh(EditorModalProgress progress)
    {
        if (m_progress.operationID != progress.operationID || !progress.canCancel)
        {
            m_cancellationQueued = false;
        }
        m_progress = progress;
        OperationStatus.Text = progress.status;
        OperationProgress.Value = progress.fraction;
        CancelOperation.IsEnabled = progress.canCancel && !m_cancellationQueued;
    }

    private void RequestCancellation()
    {
        if (CancelOperation.IsEnabled)
        {
            m_cancellationQueued = true;
            CancelOperation.IsEnabled = false;
            m_cancel(m_progress.operationID);
        }
    }
}
