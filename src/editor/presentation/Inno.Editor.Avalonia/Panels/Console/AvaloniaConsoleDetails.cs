using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Inno.Editor.Diagnostics;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaConsoleDetails : Grid
{
    private readonly ComboBox m_occurrences = new() { IsVisible = false, MaxDropDownHeight = 240 };
    private readonly ContentControl m_content = new();
    private readonly ScrollViewer m_scroll;
    private EditorConsoleOccurrence? m_entry;

    internal AvaloniaConsoleDetails()
    {
        m_occurrences.ItemTemplate = new FuncDataTemplate<EditorConsoleOccurrence>(static (
            entry,
            _
        ) => (
            entry is null ? null : new TextBlock
            {
                Text = $"{entry.time:HH:mm:ss.fff}  ·  #{entry.sequence}",
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        ));
        AutomationProperties.SetName(m_occurrences, "Console occurrence");
        m_occurrences.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (m_occurrences.SelectedItem is EditorConsoleOccurrence occurrence)
            {
                Display(occurrence);
            }
        };
        var body = new StackPanel { Margin = new Thickness(12, 8), Spacing = 8 };
        body.Children.Add(m_occurrences);
        body.Children.Add(m_content);
        m_scroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Children.Add(m_scroll);
        Display(null);
    }

    internal long? selectedSequence => m_entry?.sequence;

    internal void Show(
        EditorConsoleOccurrence? entry,
        EditorConsoleGroup? group,
        long? sequence
    ) {
        if (group is { count: > 1 })
        {
            IReadOnlyList<EditorConsoleOccurrence> occurrences = group.occurrences;
            entry = sequence is long selected ? occurrences.FirstOrDefault(value => value.sequence == selected) ?? entry : entry;
            if (m_occurrences.ItemsSource is not IReadOnlyList<EditorConsoleOccurrence> previous || !previous.SequenceEqual(occurrences))
            {
                m_occurrences.ItemsSource = occurrences;
            }
            m_occurrences.SelectedItem = entry;
            m_occurrences.IsVisible = true;
        }
        else
        {
            m_occurrences.IsVisible = false;
            m_occurrences.ItemsSource = null;
        }
        Display(entry);
    }

    private void Display(EditorConsoleOccurrence? entry)
    {
        if (ReferenceEquals(entry, m_entry) && m_content.Content is not null)
        {
            return;
        }
        m_entry = entry;
        m_scroll.Offset = default;
        m_content.Content = entry is null
                            ? new TextBlock
                            {
                                Text = "Select a log or diagnostic",
                                Classes = { "secondary" },
                                TextWrapping = TextWrapping.Wrap
                            }
                            : CreateDetails(entry);
    }

    private static StackPanel CreateDetails(EditorConsoleOccurrence entry)
    {
        var details = new StackPanel { Spacing = 8 };
        var message = new SelectableTextBlock
        {
            Text = entry.displayMessage,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeight.SemiBold
        };
        details.Children.Add(message);
        details.Children.Add(new Border { Classes = { "console-rule" } });
        var metadata = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12, RowSpacing = 4 };
        AddField(metadata, "Kind", entry.kind.ToString());
        AddField(metadata, "Level", entry.level.ToString());
        AddField(metadata, "Category", entry.category);
        AddField(metadata, "Source", entry.source);
        AddField(metadata, "File", FormatLocation(entry));
        if (entry.sessionID.isAssigned)
        {
            AddField(metadata, "Session", entry.sessionID.ToString());
        }
        AddField(metadata, "Time", entry.time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        details.Children.Add(metadata);
        if (!string.IsNullOrWhiteSpace(entry.stackTrace))
        {
            details.Children.Add(new Border { Classes = { "console-rule" } });
            details.Children.Add(new TextBlock { Text = "Stack trace", Classes = { "secondary" } });
            details.Children.Add(new SelectableTextBlock
            {
                Text = entry.stackTrace,
                TextWrapping = TextWrapping.Wrap,
                Classes = { "console-stack" }
            });
        }
        return details;
    }

    private static void AddField(
        Grid grid,
        string label,
        string value
    ) {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var title = new TextBlock { Text = label, Classes = { "secondary" } };
        SetRow(title, row);
        grid.Children.Add(title);
        var content = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        SetRow(content, row);
        SetColumn(content, 1);
        grid.Children.Add(content);
    }

    private static string FormatLocation(EditorConsoleOccurrence entry)
    {
        if (string.IsNullOrWhiteSpace(entry.file) || entry.line <= 0)
        {
            return entry.file;
        }
        return entry.column > 0 ? $"{entry.file}:{entry.line}:{entry.column}" : $"{entry.file}:{entry.line}";
    }
}
