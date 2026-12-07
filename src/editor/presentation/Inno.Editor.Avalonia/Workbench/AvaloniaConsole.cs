using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Core.Logging;
using Inno.Editor.Diagnostics;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaConsole : Grid
{
    private readonly ComboBox m_minimum = new();
    private readonly CheckBox m_collapse = new() { Content = "Collapse", Padding = new Thickness(6, 0, 0, 0) };
    private readonly ListBox m_records = new();

    private readonly TextBox m_details = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        PlaceholderText = "Select a log entry"
    };

    private EditorConsoleSnapshot? m_snapshot;
    private float m_nextRefresh;

    internal AvaloniaConsole(Action clear)
    {
        RowDefinitions = new RowDefinitions("Auto,*");
        m_minimum.ItemsSource = Enum.GetValues<LogLevel>();
        m_minimum.SelectedIndex = 0;
        var clearButton = new Button { Content = "Clear" };
        clearButton.Click += (
            _,
            _
        ) => clear();
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 4), Spacing = 8 };
        toolbar.Children.Add(m_minimum);
        toolbar.Children.Add(m_collapse);
        toolbar.Children.Add(clearButton);
        Children.Add(toolbar);
        m_minimum.SelectionChanged += (
            _,
            _
        ) => Refresh();
        m_collapse.IsCheckedChanged += (
            _,
            _
        ) => Refresh();

        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*") };
        SetRow(content, 1);
        SetColumn(m_details, 1);
        m_records.ItemTemplate = new FuncDataTemplate<ConsoleRow>((
            row,
            _
        ) => new TextBlock
        {
            Text = row?.label,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        m_records.SelectionChanged += (
            _,
            _
        ) =>
        {
            m_details.Text = m_records.SelectedItem is ConsoleRow row
                             ? string.Join(Environment.NewLine, row.entry.message, row.entry.file, row.entry.stackTrace).TrimEnd()
                             : string.Empty;
        };
        content.Children.Add(m_records);
        content.Children.Add(m_details);
        Children.Add(content);
    }

    internal void Advance(
        AvaloniaConsoleSource source,
        float totalTime
    ) {
        if (totalTime < m_nextRefresh)
        {
            return;
        }
        m_nextRefresh = totalTime + 0.25f;
        EditorConsoleSnapshot snapshot = source.Capture();
        if (snapshot.revision != m_snapshot?.revision)
        {
            m_snapshot = snapshot;
            Refresh();
        }
    }

    private void Refresh()
    {
        if (m_snapshot is not { } snapshot || m_minimum.SelectedItem is not LogLevel minimum)
        {
            return;
        }
        long? selection = (m_records.SelectedItem as ConsoleRow)?.entry.sequence;
        ConsoleRow[] rows = (m_collapse.IsChecked == true
                             ? snapshot.groups.Select(static group => new ConsoleRow(group.latest, group.occurrences.Count))
                             : snapshot.occurrences.Select(static entry => new ConsoleRow(entry, 1)))
            .Where(row => row.entry.level >= minimum)
            .ToArray();
        m_records.ItemsSource = rows;
        if (selection.HasValue)
        {
            m_records.SelectedItem = Array.Find(rows, row => row.entry.sequence == selection.Value);
        }
    }

    private sealed record ConsoleRow(
        EditorConsoleOccurrence entry,
        int count
    ) {
        internal string label
            => count > 1
               ? $"{entry.level} [{count}] {entry.message}"
               : $"{entry.level} {entry.message}";
    }
}
