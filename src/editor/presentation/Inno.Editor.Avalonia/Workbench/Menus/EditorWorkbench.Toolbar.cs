using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private const string WORKSPACE_TOOLBAR_AREA = "editor/workspace-toolbar";
    private (string action, EditorToolbarIcon icon, string tooltip, bool enabled, bool isChecked)[] m_toolbarState = [];
    private Guid m_toolbarGeneration;

    private void AdvanceWorkspaceToolbar()
    {
        EditorInteraction interaction = m_interactions.For(WORKSPACE_TOOLBAR_AREA);
        EditorToolbarModel toolbar = interaction.BuildToolbar();
        IReadOnlyList<EditorToolbarItem> items = toolbar.items;
        (string action, EditorToolbarIcon icon, string tooltip, bool enabled, bool isChecked)[] state = items.Select(item => (
            item.actionID,
            item.icon,
            item.availability.canExecute ? item.tooltip : item.availability.reason,
            item.availability.canExecute,
            item.presentation.isChecked
        )).ToArray();
        Guid generation = toolbar.generation;
        if (generation == m_toolbarGeneration && state.SequenceEqual(m_toolbarState))
        {
            return;
        }

        WorkspaceToolbar.Children.Clear();
        for (int index = 0; index < items.Count; index++)
        {
            EditorToolbarItem item = items[index];
            var button = new Button
            {
                Classes = { "toolbar", "icon" },
                Content = m_icons.Create(
                    item.icon switch
                    {
                        EditorToolbarIcon.Play => EditorIcons.PLAY,
                        EditorToolbarIcon.Pause => EditorIcons.PAUSE,
                        EditorToolbarIcon.Stop => EditorIcons.STOP,
                        EditorToolbarIcon.Step => EditorIcons.STEP_FORWARD,
                        _ => EditorIcons.INNO
                    }
                ),
                IsEnabled = item.availability.canExecute
            };
            button.Classes.Set("active", item.presentation.isChecked);
            ToolTip.SetTip(button, state[index].tooltip);
            ToolTip.SetShowOnDisabled(button, true);
            AutomationProperties.SetName(button, item.tooltip);
            var request = new EditorActionRequest(item.actionID, area: interaction.area, expectedGeneration: generation);
            button.Click += (
                _,
                _
            ) => Enqueue(() => Execute(request));
            WorkspaceToolbar.Children.Add(button);
        }
        m_toolbarGeneration = generation;
        m_toolbarState = state;
    }
}
