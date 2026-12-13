using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaFileBrowser
{
    private readonly TextBox m_search = new() { PlaceholderText = "Search assets", Margin = new Thickness(6, 3) };

    private readonly TextBlock m_noSearchResults = new()
    {
        Classes = { "secondary" },
        Text = "No matching assets",
        Margin = new Thickness(8),
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false,
        IsVisible = false
    };

    private readonly Slider m_tileSize = new()
    {
        Classes = { "editor-zoom" },
        Minimum = 72,
        Maximum = 152,
        Value = 88,
        SmallChange = 4,
        LargeChange = 16
    };

    private Grid CreateContentsPane()
    {
        AutomationProperties.SetName(m_search, "Search assets");
        AutomationProperties.SetHelpText(m_search, "Search the selected source by name. Press Escape to clear.");
        AutomationProperties.SetLiveSetting(m_noSearchResults, AutomationLiveSetting.Polite);
        m_search.TextChanged += (
            _,
            _
        ) => m_refreshEntries = true;
        m_search.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key == Key.Escape && !string.IsNullOrEmpty(m_search.Text))
            {
                m_search.Clear();
                args.Handled = true;
            }
        };
        AutomationProperties.SetName(m_tileSize, "File icon size");
        AutomationProperties.SetName(m_entries, "Folder contents");
        ToolTip.SetTip(m_tileSize, "File icon size");
        m_entries.Classes.Add("asset-grid");
        ScrollViewer.SetHorizontalScrollBarVisibility(m_entries, ScrollBarVisibility.Disabled);
        m_entries.ItemsPanel = new FuncTemplate<Panel?>(() =>
        {
            var panel = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
            panel.Bind(WrapPanel.ItemWidthProperty, m_tileSize.GetObservable(RangeBase.ValueProperty));
            return panel;
        });
        m_entries.ItemTemplate = new FuncDataTemplate<EntryRow>((
            entry,
            _
        ) => entry is null ? null : CreateEntryTile(entry));

        var pane = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Classes = { "asset-grid-pane" }
        };
        pane.Children.Add(m_search);
        SetRow(m_entries, 1);
        pane.Children.Add(m_entries);
        SetRow(m_noSearchResults, 1);
        pane.Children.Add(m_noSearchResults);
        SetRow(m_tileSize, 2);
        pane.Children.Add(m_tileSize);
        return pane;
    }

    private StackPanel CreateEntryTile(EntryRow entry)
    {
        var tile = new StackPanel { Spacing = 4 };
        TextBlock icon = m_icons.Create(entry.icon);
        icon.Classes.Add("asset-tile-icon");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Bind(TextBlock.FontSizeProperty, new ReflectionBinding(nameof(Slider.Value))
        {
            Source = m_tileSize,
            Converter = new FuncValueConverter<double, double>(static width => Math.Round(width / 3))
        });
        tile.Children.Add(icon);
        var caption = new TextBlock
        {
            Text = entry.name,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var editable = new InlineEditableCaption(caption, m_rename);
        tile.Children.Add(editable);
        m_itemActions.BindRename(
            editable,
            () => ReferenceEquals(m_entries.SelectedItem, entry) ? EntryActions(entry, includeSelection: true) : default
        );
        if (entry.searchFolder is { } folder)
        {
            tile.Children.Add(new TextBlock
            {
                Classes = { "secondary" },
                Text = folder,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        ToolTip.SetTip(tile, entry.searchFolder is { } searchFolder ? searchFolder + @"\" + entry.name : entry.name);
        return tile;
    }
}
