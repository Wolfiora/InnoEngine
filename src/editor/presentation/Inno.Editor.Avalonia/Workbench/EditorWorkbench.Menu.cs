using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private const string C_MENU_AREA = "editor/main-menu";
    private readonly NativeMenu? m_nativeMenu;
    private Guid m_menuGeneration;
    private bool m_menuNeedsRefresh = true;
    private bool m_nativeMenuOpen;

    private void AdvanceMenu()
    {
        IReadOnlyList<EditorActionDescriptor> actions = m_interactions.Describe();
        Guid generation = actions.Count == 0 ? Guid.Empty : actions[0].generation;
        if (MainMenu.IsOpen || m_nativeMenuOpen || (!m_menuNeedsRefresh && generation == m_menuGeneration))
        {
            return;
        }

        EditorInteraction interaction = m_interactions.For(C_MENU_AREA);
        IReadOnlyList<EditorMenuItem> items = interaction.BuildMenu().items;
        if (m_nativeMenu is null)
        {
            MainMenu.ItemsSource = CreateMenuItems(interaction, items, generation);
        }
        else
        {
            // The macOS menu exporter retains the original root until its window closes.
            m_nativeMenu.Items.Clear();
            PopulateNativeMenu(m_nativeMenu, interaction, items, generation, topLevel: true);
            AddNativeWindowCommands(m_nativeMenu);
        }
        m_menuGeneration = generation;
        m_menuNeedsRefresh = false;
    }

    private void PopulateNativeMenu(
        NativeMenu menu,
        EditorInteraction interaction,
        IReadOnlyList<EditorMenuItem> items,
        Guid generation,
        bool topLevel = false
    ) {
        foreach (EditorMenuItem item in items)
        {
            if (menu.Items.Count != 0 && item.separatorBefore && !topLevel)
            {
                menu.Add(new NativeMenuItemSeparator());
            }

            var entry = new NativeMenuItem(item.label)
            {
                IsEnabled = item.availability.canExecute,
                ToolTip = item.availability.reason
            };
            if (item.children.Count != 0)
            {
                var submenu = new NativeMenu();
                PopulateNativeMenu(submenu, interaction, item.children, generation);
                if (topLevel)
                {
                    submenu.Opening += (
                        _,
                        _
                    ) => m_nativeMenuOpen = true;
                    submenu.Closed += (
                        _,
                        _
                    ) => m_nativeMenuOpen = false;
                }
                entry.Menu = submenu;
            }
            else
            {
                bool themeToggle = item.actionID == AvaloniaLightThemeAction.C_ID;
                entry.IsChecked = item.presentation.isChecked;
                entry.ToggleType = themeToggle || item.presentation.isChecked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None;
                if (themeToggle)
                {
                    // AppKit can reopen the submenu before the next workbench menu refresh.
                    menu.NeedsUpdate += (
                        _,
                        _
                    ) => entry.IsChecked = AvaloniaLightThemeAction.isLight;
                }
                if (interaction.TryGetShortcut(item.actionID, out HotKeyGesture shortcut))
                {
                    entry.Gesture = GetMenuGesture(shortcut);
                }
                if (entry.IsEnabled)
                {
                    EditorActionRequest request = CreateMenuRequest(interaction, item, generation);
                    entry.Click += (
                        _,
                        _
                    ) => m_pending.Enqueue(() => Execute(request));
                }
            }
            menu.Add(entry);
        }
    }

    private void AddNativeWindowCommands(NativeMenu root)
    {
        NativeMenuItem? entry = root.Items.OfType<NativeMenuItem>().FirstOrDefault(static item => item.Header == "Window");
        if (entry is null)
        {
            entry = new NativeMenuItem("Window") { Menu = new NativeMenu() };
            NativeMenuItem? tools = root.Items.OfType<NativeMenuItem>().FirstOrDefault(static item => item.Header == "Tools");
            root.Items.Insert(tools is null ? root.Items.Count : root.Items.IndexOf(tools), entry);
        }

        NativeMenu menu = entry.Menu!;
        if (menu.Items.Count != 0)
        {
            menu.Items.Insert(0, new NativeMenuItemSeparator());
        }
        var minimize = new NativeMenuItem("Minimize") { Gesture = new KeyGesture(Key.M, KeyModifiers.Meta) };
        minimize.Click += (
            _,
            _
        ) =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                window.WindowState = WindowState.Minimized;
            }
        };
        var zoom = new NativeMenuItem("Zoom");
        zoom.Click += (
            _,
            _
        ) =>
        {
            if (TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Normal or WindowState.Maximized } window)
            {
                window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            }
        };
        menu.Items.Insert(0, zoom);
        menu.Items.Insert(0, minimize);
    }

    private List<Control> CreateMenuItems(
        EditorInteraction interaction,
        IReadOnlyList<EditorMenuItem> items,
        Guid generation
    ) {
        List<Control> controls = [];
        foreach (EditorMenuItem item in items)
        {
            if (controls.Count != 0 && item.separatorBefore)
            {
                controls.Add(new Separator());
            }

            var menu = new MenuItem
            {
                Header = item.label,
                IsEnabled = item.availability.canExecute
            };
            if (item.children.Count != 0)
            {
                menu.ItemsSource = CreateMenuItems(interaction, item.children, generation);
            }
            else
            {
                BindMenuAction(menu, interaction, item, generation);
            }
            controls.Add(menu);
        }
        return controls;
    }

    private void BindMenuAction(
        MenuItem menu,
        EditorInteraction interaction,
        EditorMenuItem item,
        Guid generation
    ) {
        if (item.presentation.isChecked)
        {
            menu.ToggleType = MenuItemToggleType.CheckBox;
            menu.IsChecked = true;
        }
        if (interaction.TryGetShortcut(item.actionID, out HotKeyGesture shortcut))
        {
            menu.InputGesture = GetMenuGesture(shortcut);
        }
        if (!menu.IsEnabled)
        {
            ToolTip.SetTip(menu, item.availability.reason);
            ToolTip.SetShowOnDisabled(menu, true);
            return;
        }

        // Construct a transport request while the generation is current. The menu may
        // remain open across frames, so its handler only captures the serialized request.
        EditorActionRequest request = CreateMenuRequest(interaction, item, generation);
        menu.Click += (
            _,
            _
        ) => m_pending.Enqueue(() => Execute(request));
    }

    private EditorActionRequest CreateMenuRequest(
        EditorInteraction interaction,
        EditorMenuItem item,
        Guid generation
    ) => item.argument is { } argument
         ? m_interactions.CreateRequest(item.actionID, argument, area: interaction.area)
         : new EditorActionRequest(item.actionID, area: interaction.area, expectedGeneration: generation);

    private void OnMenuPointerEntered(
        object? sender,
        PointerEventArgs args
    ) => m_menuNeedsRefresh = true;

    private static KeyGesture? GetMenuGesture(HotKeyGesture shortcut)
    {
        if (!Enum.TryParse(shortcut.key.ToString(), out Key key))
        {
            return null;
        }
        KeyModifiers modifiers = KeyModifiers.None;
        if ((shortcut.modifiers & KeyModifier.Control) != 0)
        {
            modifiers |= KeyModifiers.Control;
        }
        if ((shortcut.modifiers & KeyModifier.Super) != 0)
        {
            modifiers |= KeyModifiers.Meta;
        }
        if ((shortcut.modifiers & KeyModifier.Alt) != 0)
        {
            modifiers |= KeyModifiers.Alt;
        }
        if ((shortcut.modifiers & KeyModifier.Shift) != 0)
        {
            modifiers |= KeyModifiers.Shift;
        }
        return new KeyGesture(key, modifiers);
    }
}
