using System;
using Avalonia.Controls;
using Inno.Editor.Scripting;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private AvaloniaCompilationWindow? m_compilationWindow;
    private EditorScriptCompilationState? m_compilationState;

    private void AdvanceCompilation()
    {
        _ = m_interactions.TryGetModule(out IEditorScriptCompilation? scripting);
        EditorScriptCompilationState? state = scripting?.state;
        if (m_compilationState != state)
        {
            m_compilationState = state;
            m_menuNeedsRefresh = true;
        }
        if (scripting is not { requiresExclusiveProgress: true }
            || m_exportWindow is not null
            || m_settingsWindow is not null
        ) {
            m_compilationWindow?.Close();
            return;
        }
        EditorScriptCompilationProgress progress = scripting.progress;
        if (m_compilationWindow is { } current)
        {
            current.Refresh(progress);
        }
        else if (dialogOwner is Window owner)
        {
            var dialog = new AvaloniaCompilationWindow(QueueCompilationCancellation);
            m_compilationWindow = dialog;
            dialog.Refresh(progress);
            _ = ShowDialogAsync(
                dialog,
                owner,
                () =>
                {
                    if (ReferenceEquals(m_compilationWindow, dialog))
                    {
                        m_compilationWindow = null;
                    }
                }
            );
        }
    }

    private void QueueCompilationCancellation(long operationID)
    {
        if (m_interactions.TryGetModule(out IEditorScriptCompilation? scripting) && scripting is not null)
        {
            var origin = new WeakReference<IEditorScriptCompilation>(scripting);
            m_pending.Enqueue(() =>
            {
                if (origin.TryGetTarget(out IEditorScriptCompilation? expected)
                    && m_interactions.TryGetModule(out IEditorScriptCompilation? active)
                    && ReferenceEquals(expected, active)
                ) {
                    expected.CancelCompilation(operationID);
                }
            });
        }
    }
}
