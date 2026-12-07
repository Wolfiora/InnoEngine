using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private readonly Dictionary<EditorPanelExtension, (TabItem tab, EditorPanelContent content)> m_panelTabs = [];
    private readonly HashSet<EditorPanelExtension> m_visiblePanels = [];
    private readonly List<EditorPanelExtension> m_retiredPanels = [];

    private void AdvancePanels(
        EditorContext context,
        IReadOnlyList<EditorPanelExtension> panels
    ) {
        m_visiblePanels.Clear();
        foreach (EditorPanelExtension panel in panels)
        {
            if (panel.Supports<AvaloniaStandardPanel>())
            {
                AdvanceStandardPanel(panel);
                continue;
            }
            if (!panel.isOpen || panel.isClosing || !panel.Supports<EditorContentPanel>() || !panel.Draw(context))
            {
                continue;
            }

            _ = panel.TryPresent<EditorContentPanel>(view => PresentPanel(panel, view));
        }

        foreach (EditorPanelExtension panel in m_panelTabs.Keys)
        {
            if (!m_visiblePanels.Contains(panel))
            {
                m_retiredPanels.Add(panel);
            }
        }
        foreach (EditorPanelExtension panel in m_retiredPanels)
        {
            TabItem tab = m_panelTabs[panel].tab;
            tab.Content = null;
            InspectorDock.Items.Remove(tab);
            _ = m_panelTabs.Remove(panel);
        }
        if (m_retiredPanels.Count != 0 && !InspectorTab.IsVisible && m_panelTabs.Count == 0)
        {
            ShowInspector.IsChecked = false;
        }
        // A panel can finish closing on the frame after its menu action completes.
        m_menuNeedsRefresh |= m_retiredPanels.Count != 0;
        m_retiredPanels.Clear();
        UpdateBottomDock();
    }

    private void AdvanceStandardPanel(EditorPanelExtension panel)
    {
        bool open = panel.isOpen && !panel.isClosing;
        bool focus = open && panel.TakeFocusRequest();
        switch (panel.id)
        {
            case AvaloniaStandardPanel.C_HIERARCHY:
                ShowHierarchy.IsChecked = open;
                break;
            case AvaloniaStandardPanel.C_INSPECTOR:
                bool visibilityChanged = InspectorTab.IsVisible != open;
                InspectorTab.IsVisible = open;
                if (focus || (visibilityChanged && (open || m_panelTabs.Count == 0)))
                {
                    ShowInspector.IsChecked = open;
                }
                if (focus || (open && InspectorDock.SelectedItem is null))
                {
                    InspectorDock.SelectedItem = InspectorTab;
                }
                else if (!open && InspectorDock.SelectedItem == InspectorTab)
                {
                    InspectorDock.SelectedItem = InspectorDock.Items.Count > 1 ? InspectorDock.Items[1] : null;
                }
                break;
            case AvaloniaStandardPanel.C_SCENE:
            case AvaloniaStandardPanel.C_GAME:
                m_dock.SetViewportOpen(panel.id == AvaloniaStandardPanel.C_GAME, open, focus);
                break;
            case AvaloniaStandardPanel.C_SHADER:
                if (open)
                {
                    AvaloniaShaderGraphWindow? window = ShowShaderGraph();
                    if (focus)
                    {
                        window?.Activate();
                    }
                }
                else
                {
                    CloseShaderGraph();
                }
                break;
            case AvaloniaStandardPanel.C_ASSETS:
                SetBottomPanel(AssetsTab, open, focus);
                break;
            case AvaloniaStandardPanel.C_CONSOLE:
                SetBottomPanel(ConsoleTab, open, focus);
                break;
            case AvaloniaStandardPanel.C_STATS:
                SetBottomPanel(StatisticsTab, open, focus);
                break;
        }
    }

    private void SetBottomPanel(
        TabItem tab,
        bool open,
        bool focus
    ) {
        tab.IsVisible = open;
        if (open && (focus || BottomDock.SelectedItem is null))
        {
            BottomDock.SelectedItem = tab;
        }
        else if (!open && BottomDock.SelectedItem == tab)
        {
            BottomDock.SelectedItem = AssetsTab.IsVisible
                                      ? AssetsTab
                                      : ConsoleTab.IsVisible
                                        ? ConsoleTab
                                        : StatisticsTab.IsVisible
                                          ? StatisticsTab
                                          : null;
        }
    }

    private void UpdateBottomDock()
    {
        bool visible = AssetsTab.IsVisible || ConsoleTab.IsVisible || StatisticsTab.IsVisible;
        if (BottomPane.IsVisible == visible)
        {
            return;
        }
        RowDefinition upper = Workspace.RowDefinitions[0];
        RowDefinition splitter = Workspace.RowDefinitions[1];
        RowDefinition bottom = Workspace.RowDefinitions[2];
        if (!visible)
        {
            m_bottomFraction = bottom.Height.Value / (upper.Height.Value + bottom.Height.Value);
        }
        BottomPane.IsVisible = visible;
        BottomSplitter.IsVisible = visible;
        upper.Height = new GridLength(visible ? 1 - m_bottomFraction : 1, GridUnitType.Star);
        splitter.Height = new GridLength(visible ? 4 : 0);
        bottom.MinHeight = visible ? 84 : 0;
        bottom.Height = new GridLength(visible ? m_bottomFraction : 0, GridUnitType.Star);
    }

    private void ClearPanels()
    {
        foreach ((TabItem tab, EditorPanelContent _) in m_panelTabs.Values)
        {
            tab.Content = null;
            InspectorDock.Items.Remove(tab);
        }
        m_panelTabs.Clear();
        m_visiblePanels.Clear();
    }

    private void PresentPanel(
        EditorPanelExtension panel,
        EditorContentPanel view
    ) {
        if (view.content is not { } content)
        {
            return;
        }

        if (!m_panelTabs.TryGetValue(panel, out (TabItem tab, EditorPanelContent content) mounted))
        {
            mounted.tab = new TabItem { Header = panel.title, Content = CreatePanelContent(content) };
            m_panelTabs.Add(panel, (mounted.tab, content));
            InspectorDock.Items.Add(mounted.tab);
        }
        else if (!ReferenceEquals(mounted.content, content))
        {
            mounted.tab.Content = CreatePanelContent(content);
            m_panelTabs[panel] = (mounted.tab, content);
        }

        _ = m_visiblePanels.Add(panel);
        if (panel.TakeFocusRequest())
        {
            InspectorDock.SelectedItem = mounted.tab;
            ShowInspector.IsChecked = true;
        }
    }

    private static ScrollViewer CreatePanelContent(EditorPanelContent content)
        => new() { Content = CreateExtensionContent(content), Padding = new Thickness(12) };

    private static StackPanel CreateExtensionContent(EditorPanelContent content)
    {
        var items = new StackPanel { Spacing = 8 };
        content.Present(
            text => items.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }),
            (
                label,
                activate
            ) =>
            {
                var button = new Button { Content = label };
                button.Click += (
                    _,
                    _
                ) => activate();
                items.Children.Add(button);
            }
        );
        return items;
    }
}
