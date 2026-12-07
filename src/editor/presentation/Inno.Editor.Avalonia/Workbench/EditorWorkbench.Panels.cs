using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private readonly Dictionary<EditorPanelExtension, (Control control, object content, Geometry? icon)> m_panelTabs = [];
    private readonly HashSet<EditorPanelExtension> m_visiblePanels = [];
    private readonly HashSet<EditorPanelExtension> m_closingPanels = [];
    private readonly List<EditorPanelExtension> m_retiredPanels = [];
    private readonly Dictionary<StackPanel, (string id, string title, bool active)[]> m_railPanels = [];

    internal void MoveFocusOutsidePluginPanel(Decorator? closingHost = null)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(closingHost ?? (Visual)this);
        if (topLevel?.FocusManager.GetFocusedElement() is not Visual focused)
        {
            return;
        }

        bool containsFocus = closingHost?.IsVisualAncestorOf(focused)
                             ?? m_panelTabs.Values.Any(mounted => (
                                 mounted.control is Decorator host && host.IsVisualAncestorOf(focused)
                             ));
        if (containsFocus)
        {
            if (topLevel == TopLevel.GetTopLevel(this))
            {
                _ = Focus();
            }
            else
            {
                _ = topLevel.Focus();
            }
        }
    }

    private void AdvancePanels(
        EditorContext context,
        IReadOnlyList<EditorPanelExtension> panels
    ) {
        m_visiblePanels.Clear();
        // Action dispatch can precede close callbacks by a frame. Refresh availability when the callbacks finish.
        m_menuNeedsRefresh |= m_closingPanels.RemoveWhere(static panel => !panel.isClosing) != 0;
        foreach (EditorPanelExtension panel in panels)
        {
            if (panel.isClosing)
            {
                _ = m_closingPanels.Add(panel);
            }
            if (panel.Supports<AvaloniaStandardPanel>())
            {
                AdvanceStandardPanel(panel);
                continue;
            }
            if (!panel.isOpen || panel.isClosing
                || (!panel.Supports<EditorContentPanel>() && !panel.Supports<AvaloniaEditorPanel>())
                || !panel.Draw(context)
            ) {
                continue;
            }

            if (panel.Supports<AvaloniaEditorPanel>())
            {
                _ = panel.TryPresent<AvaloniaEditorPanel>(view =>
                {
                    if (view.host is { } host)
                    {
                        PresentPanel(panel, host, () => host, view.panelIconPath);
                    }
                });
            }
            else
            {
                _ = panel.TryPresent<EditorContentPanel>(view =>
                {
                    if (view.content is { } content)
                    {
                        PresentPanel(panel, content, () => CreatePanelContent(content));
                    }
                });
            }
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
            if (!m_visiblePanels.Any(visible => visible.id == panel.id))
            {
                m_dock.Hide(panel.id);
            }
            _ = m_panelTabs.Remove(panel);
        }
        // A panel can finish closing on the frame after its menu action completes.
        m_menuNeedsRefresh |= m_retiredPanels.Count != 0;
        m_retiredPanels.Clear();
        UpdateDockRegions();
    }

    private void AdvanceStandardPanel(EditorPanelExtension panel)
    {
        bool open = panel.isOpen && !panel.isClosing;
        if (open)
        {
            Control content = panel.id == AvaloniaStandardPanel.C_SHADER ? ShowShaderGraph() : m_standardPanels[panel.id];
            m_dock.Show(panel.id, panel.title, content, icon: null, panel.TakeFocusRequest());
        }
        else
        {
            if (panel.id == AvaloniaStandardPanel.C_SHADER)
            {
                CloseShaderGraph();
            }
            m_dock.Hide(panel.id);
        }
    }

    private void UpdateRail(
        DockControl dock,
        StackPanel rail
    ) {
        (string id, string title, bool active)[] panels = m_dock.RailPanels(dock).ToArray();
        if (m_railPanels.TryGetValue(rail, out var previous) && previous.SequenceEqual(panels))
        {
            return;
        }
        rail.Children.Clear();
        m_railPanels[rail] = panels;
        foreach ((string id, string title, bool active) in panels)
        {
            var button = new Button { Content = m_dock.CreateIcon(id) };
            button.Classes.Add("tool-window");
            button.Classes.Add("rail");
            button.Classes.Set("active", active);
            ToolTip.SetTip(button, title);
            AutomationProperties.SetName(button, title);
            button.Click += (
                _,
                _
            ) => m_pending.Enqueue(() => _ = m_interactions.For("editor/global").Execute(
                active ? "editor/close-panel" : "editor/open-panel",
                id
            ));
            rail.Children.Add(button);
        }
    }

    private void UpdateDockRegions()
    {
        UpdateRail(LeftDock, LeftRail);
        UpdateRail(RightDock, RightRail);
        UpdateRail(BottomDock, BottomRail);
        bool dragging = m_dock.isDragging;
        UpdateSidePane(LeftPane, 1, 2, 120, dragging || m_dock.HasOpenPanels(LeftDock), ref m_hierarchyWeight);
        UpdateSidePane(RightPane, 5, 4, 140, dragging || m_dock.HasOpenPanels(RightDock), ref m_inspectorWeight);
        bool visible = dragging || m_dock.HasOpenPanels(BottomDock);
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
        splitter.Height = visible ? REGION_GUTTER : new GridLength(0);
        bottom.MinHeight = visible ? 84 : 0;
        bottom.Height = new GridLength(visible ? m_bottomFraction : 0, GridUnitType.Star);
    }

    private void ClearPanels()
    {
        // The native app menu can clear keyboard focus while the window still remembers a plugin control.
        // Replace that focus record before removing the tabs from the window's visual tree.
        if (m_panelTabs.Values.Any(static mounted => mounted.control is Decorator))
        {
            _ = Focus();
        }
        foreach (EditorPanelExtension panel in m_panelTabs.Keys)
        {
            m_dock.ClearContent(panel.id);
        }
        m_panelTabs.Clear();
        m_visiblePanels.Clear();
        m_closingPanels.Clear();
    }

    private void PresentPanel(
        EditorPanelExtension panel,
        object content,
        Func<Control> createContent,
        string? iconPath = null
    ) {
        if (!m_panelTabs.TryGetValue(panel, out var mounted) || !ReferenceEquals(mounted.content, content))
        {
            mounted = (createContent(), content, iconPath is null ? null : Geometry.Parse(iconPath));
            m_panelTabs[panel] = mounted;
        }
        _ = m_visiblePanels.Add(panel);
        m_dock.Show(panel.id, panel.title, mounted.control, mounted.icon, panel.TakeFocusRequest());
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
