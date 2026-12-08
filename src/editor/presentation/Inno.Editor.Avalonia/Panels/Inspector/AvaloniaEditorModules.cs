using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaEditorModules : ListBox
{
    private readonly IEditorInteractionHost m_interactions;
    private (string id, string name)[] m_modules = [];
    private bool m_refreshing;

    internal AvaloniaEditorModules(
        IEditorInteractionHost interactions,
        Action<Action> enqueue
    ) {
        m_interactions = interactions;
        Classes.Add("editor-module-list");
        AutomationProperties.SetName(this, "Editor Modules");
        ItemTemplate = new FuncDataTemplate<(string id, string name)>(static (
            module,
            _
        ) => CreateRow(module));
        SelectionChanged += (
            _,
            _
        ) =>
        {
            if (!m_refreshing && SelectedIndex >= 0 && SelectedIndex < m_modules.Length)
            {
                string selection = EditorModulesPanel.C_SELECTION_PREFIX + m_modules[SelectedIndex].id;
                enqueue(() => m_interactions.SetSelection(selection));
            }
        };
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(ListBox);

    internal void Refresh()
    {
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)
        {
            return;
        }
        (string id, string name)[] current = m_interactions.GetModuleDeclarations()
            .OrderBy(static module => module.name, StringComparer.Ordinal)
            .ToArray();
        m_refreshing = true;
        try
        {
            if (!m_modules.SequenceEqual(current))
            {
                m_modules = current;
                ItemsSource = current;
            }
            if (m_interactions.selection.selectedTarget is string target
                && target.StartsWith(EditorModulesPanel.C_SELECTION_PREFIX, StringComparison.Ordinal)
            ) {
                string id = target[EditorModulesPanel.C_SELECTION_PREFIX.Length..];
                SelectedIndex = Array.FindIndex(m_modules, module => module.id == id);
            }
            else
            {
                SelectedIndex = -1;
            }
        }
        finally
        {
            m_refreshing = false;
        }
    }

    private static StackPanel CreateRow((string id, string name) module)
    {
        var row = new StackPanel { Spacing = 1 };
        row.Children.Add(
            new TextBlock { Text = module.name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis }
        );
        row.Children.Add(
            new TextBlock { Text = module.id, FontSize = 11, Classes = { "secondary" }, TextTrimming = TextTrimming.CharacterEllipsis }
        );
        string description = $"{module.name} ({module.id})";
        AutomationProperties.SetName(row, description);
        ToolTip.SetTip(row, description);
        return row;
    }
}
