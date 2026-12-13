using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scripting;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private AvaloniaProgressWindow? m_progressWindow;
    private WeakReference<EditorModalExtension>? m_progressOwner;
    private long? m_pendingProgressCancellation;
    private EditorScriptCompilationState? m_compilationState;

    private void AdvanceProgress(IReadOnlyList<EditorModalExtension> modals)
    {
        _ = m_interactions.TryGetModule(out IEditorScriptCompilation? scripting);
        EditorScriptCompilationState? state = scripting?.state;
        if (m_compilationState != state)
        {
            m_compilationState = state;
            m_menuNeedsRefresh = true;
        }
        if (m_workspaceWindows.Count == 0)
        {
            foreach (EditorModalExtension modal in modals)
            {
                if (modal.TryGetProgress(out EditorModalProgress progress))
                {
                    ShowProgress(modal, progress);
                    return;
                }
            }
        }
        m_progressWindow?.Close();
    }

    private void ShowProgress(
        EditorModalExtension modal,
        EditorModalProgress progress
    ) {
        if (m_progressWindow is { } active)
        {
            if (m_progressOwner?.TryGetTarget(out EditorModalExtension? current) == true && ReferenceEquals(current, modal))
            {
                if (m_pendingProgressCancellation is { } operationID)
                {
                    m_pendingProgressCancellation = null;
                    modal.CancelProgress(operationID);
                }
                active.Title = progress.title ?? modal.title;
                active.Refresh(progress);
            }
            else
            {
                active.Close();
            }
            return;
        }
        if (dialogOwner is not { } owner)
        {
            return;
        }

        var dialog = new AvaloniaProgressWindow(operationID => m_pendingProgressCancellation = operationID)
        {
            Title = progress.title ?? modal.title
        };
        m_progressWindow = dialog;
        m_progressOwner = new WeakReference<EditorModalExtension>(modal);
        dialog.Refresh(progress);
        _ = ShowDialogAsync(dialog, owner, () => ClearProgress(dialog));
    }

    private void ClearProgress(AvaloniaProgressWindow dialog)
    {
        if (ReferenceEquals(m_progressWindow, dialog))
        {
            m_progressWindow = null;
            m_progressOwner = null;
            m_pendingProgressCancellation = null;
        }
    }
}
