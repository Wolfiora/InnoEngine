using System;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Editor.Scripting;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaCompilationWindow : Window
{
    private readonly Action<long> m_cancel;
    private EditorScriptCompilationProgress m_progress;
    private bool m_cancellationQueued;

    internal AvaloniaCompilationWindow(Action<long> cancel)
    {
        m_cancel = cancel;
        InitializeComponent();
        CancelCompilation.Click += (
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
        if (!e.Handled && e.Key == Key.W && e.KeyModifiers == KeyModifiers.Meta)
        {
            e.Handled = true;
            RequestCancellation();
        }
    }

    internal void Refresh(EditorScriptCompilationProgress progress)
    {
        if (m_progress.operationID != progress.operationID || !progress.canCancel)
        {
            m_cancellationQueued = false;
        }
        m_progress = progress;
        CompilationStatus.Text = progress.status;
        CompilationProgress.Value = progress.fraction;
        CancelCompilation.IsEnabled = progress.canCancel && !m_cancellationQueued;
    }

    private void RequestCancellation()
    {
        if (CancelCompilation.IsEnabled)
        {
            m_cancellationQueued = true;
            CancelCompilation.IsEnabled = false;
            m_cancel(m_progress.operationID);
        }
    }
}
