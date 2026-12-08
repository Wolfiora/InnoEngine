using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private readonly Dictionary<EditorModalExtension, AvaloniaWindowExtension.WindowSession> m_workspaceWindows = [];

    internal void Enqueue(Action action) => m_pending.Enqueue(action);

    private void AdvanceWorkspaceWindows(IReadOnlyList<EditorModalExtension> extensions)
    {
        foreach ((EditorModalExtension extension, AvaloniaWindowExtension.WindowSession session) in m_workspaceWindows.ToArray())
        {
            bool keepOpen = false;
            if (extensions.Contains(extension))
            {
                _ = extension.TryPresent<AvaloniaWindowExtension>(_ => keepOpen = session.advance());
            }
            if (!keepOpen)
            {
                session.retire();
            }
        }

        foreach (EditorModalExtension extension in extensions)
        {
            if (dialogOwner is not { } owner || m_workspaceWindows.ContainsKey(extension))
            {
                continue;
            }
            _ = extension.TryPresent<AvaloniaWindowExtension>(adapter =>
            {
                if (!adapter.isVisible || adapter.Open(this) is not { } session)
                {
                    return;
                }
                m_workspaceWindows.Add(extension, session);
                ShowWorkspaceWindow(
                    session.window,
                    owner,
                    adapter.blocksInteraction,
                    () => CompleteWorkspaceWindow(extension, session),
                    session.fail
                );
            });
        }
    }

    private void CompleteWorkspaceWindow(
        EditorModalExtension extension,
        AvaloniaWindowExtension.WindowSession session
    ) {
        if (m_workspaceWindows.Remove(extension))
        {
            session.closed();
        }
    }

    private void CloseWorkspaceWindows()
    {
        foreach (AvaloniaWindowExtension.WindowSession session in m_workspaceWindows.Values.ToArray())
        {
            session.retire();
        }
    }

    private void UpdateSettingsDragOrder(bool dragging)
    {
        foreach (AvaloniaWindowExtension.WindowSession session in m_workspaceWindows.Values)
        {
            session.assetDragChanged?.Invoke(dragging && m_activeDialog is null);
        }
    }
}
