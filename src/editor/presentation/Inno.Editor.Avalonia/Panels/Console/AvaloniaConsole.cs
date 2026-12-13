using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Core.Logging;
using Inno.Editor.Diagnostics;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaConsole : Grid
{
    private readonly EditorIcons m_icons = new();
    private readonly ComboBox m_minimum = new();
    private readonly CheckBox m_collapse = new() { Content = "Collapse", Padding = new Thickness(6, 0, 0, 0) };
    private readonly ListBox m_records = new() { Classes = { "console-records" } };
    private readonly AvaloniaConsoleDetails m_details = new();
    private readonly TextBlock m_messageCount = new() { Text = "0" };
    private readonly TextBlock m_warningCount = new() { Text = "0" };
    private readonly TextBlock m_errorCount = new() { Text = "0" };

    private EditorConsoleSnapshot? m_snapshot;
    private float m_nextRefresh;
    private bool m_refreshing;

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
        var toolbar = new WrapPanel { Margin = new Thickness(8, 4), ItemSpacing = 8, LineSpacing = 4 };
        toolbar.Children.Add(m_minimum);
        toolbar.Children.Add(m_collapse);
        toolbar.Children.Add(clearButton);
        toolbar.Children.Add(CreateSeverityCount(m_messageCount, EditorIcons.CIRCLE_INFO, "console-info", "Messages"));
        toolbar.Children.Add(CreateSeverityCount(m_warningCount, EditorIcons.TRIANGLE_EXCLAMATION, "console-warning", "Warnings"));
        toolbar.Children.Add(CreateSeverityCount(m_errorCount, EditorIcons.CIRCLE_XMARK, "console-error", "Errors"));
        Children.Add(toolbar);
        m_minimum.SelectionChanged += (
            _,
            _
        ) => Refresh();
        m_collapse.IsCheckedChanged += (
            _,
            _
        ) => Refresh();

        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,7,2*") };
        SetRow(content, 1);
        var dividerLine = new Border
        {
            Classes = { "console-divider" },
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Width = 1
        };
        SetColumn(dividerLine, 1);
        var divider = new GridSplitter
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext
        };
        SetColumn(divider, 1);
        SetColumn(m_details, 2);
        m_records.ItemTemplate = new FuncDataTemplate<ConsoleRow>((
            row,
            _
        ) => row is null ? null : CreateRow(row));
        m_records.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (!m_refreshing)
            {
                ShowSelection();
            }
        };
        content.Children.Add(m_records);
        content.Children.Add(dividerLine);
        content.Children.Add(divider);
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
            UpdateSeverityCounts(snapshot);
            Refresh();
        }
    }

    private void UpdateSeverityCounts(EditorConsoleSnapshot snapshot)
    {
        int warnings = 0;
        int errors = 0;
        foreach (EditorConsoleOccurrence entry in snapshot.occurrences)
        {
            if (entry.level == LogLevel.Warn)
            {
                warnings++;
            }
            else if (entry.level >= LogLevel.Error)
            {
                errors++;
            }
        }
        m_messageCount.Text = (snapshot.occurrences.Count - warnings - errors).ToString();
        m_warningCount.Text = warnings.ToString();
        m_errorCount.Text = errors.ToString();
    }

    private void Refresh()
    {
        if (m_snapshot is not { } snapshot || m_minimum.SelectedItem is not LogLevel minimum)
        {
            return;
        }
        ConsoleRow? previous = m_records.SelectedItem as ConsoleRow;
        long? sequence = m_details.selectedSequence;
        ConsoleRow[] rows = (m_collapse.IsChecked == true
                             ? snapshot.groups.Select(static group => new ConsoleRow(group.latest, group))
                             : snapshot.occurrences.Select(static entry => new ConsoleRow(entry, null)))
            .Where(row => row.entry.level >= minimum)
            .ToArray();
        m_refreshing = true;
        try
        {
            m_records.ItemsSource = rows;
            if (previous is not null && sequence is long selected)
            {
                m_records.SelectedItem = Array.Find(
                    rows,
                    row => (
                        row.entry.sequence == selected
                        || row.group is { } group && (group.identity == previous.group?.identity
                                                      || group.occurrences.Any(entry => entry.sequence == selected))
                    )
                );
            }
        }
        finally
        {
            m_refreshing = false;
        }
        ShowSelection(sequence);
    }

    private void ShowSelection(long? sequence = null)
    {
        ConsoleRow? selection = m_records.SelectedItem as ConsoleRow;
        m_details.Show(selection?.entry, selection?.group, sequence);
    }

    private StackPanel CreateSeverityCount(
        TextBlock count,
        string glyph,
        string severityClass,
        string name
    ) {
        var badge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 4
        };
        TextBlock icon = m_icons.Create(glyph);
        icon.Classes.Add(severityClass);
        badge.Children.Add(icon);
        badge.Children.Add(count);
        AutomationProperties.SetName(count, name);
        ToolTip.SetTip(badge, name);
        return badge;
    }

    private Grid CreateRow(ConsoleRow row)
    {
        (string glyph, string severityClass) = row.entry.level switch
        {
            LogLevel.Debug => (EditorIcons.BUG, "secondary"),
            LogLevel.Info => (EditorIcons.CIRCLE_INFO, "console-info"),
            LogLevel.Warn => (EditorIcons.TRIANGLE_EXCLAMATION, "console-warning"),
            LogLevel.Error => (EditorIcons.CIRCLE_XMARK, "console-error"),
            LogLevel.Fatal => (EditorIcons.SKULL_CROSSBONES, "console-error"),
            _ => (EditorIcons.FILE, "secondary")
        };
        var preview = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 6 };
        TextBlock icon = m_icons.Create(glyph);
        icon.Classes.Add(severityClass);
        preview.Children.Add(icon);
        var level = new TextBlock
        {
            Text = $"[{row.entry.level}]",
            Classes = { severityClass },
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(level, 1);
        preview.Children.Add(level);
        string message = row.entry.displayMessage;
        int breakIndex = message.AsSpan().IndexOfAny('\r', '\n');
        var summary = new TextBlock
        {
            Text = breakIndex < 0 ? message : message[..breakIndex],
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(summary, 2);
        preview.Children.Add(summary);
        if (row.group is { count: > 1 } group)
        {
            var count = new TextBlock
            {
                Text = $"×{group.count}",
                Classes = { "secondary" },
                VerticalAlignment = VerticalAlignment.Center
            };
            SetColumn(count, 3);
            preview.Children.Add(count);
        }
        return preview;
    }

    private sealed record ConsoleRow(
        EditorConsoleOccurrence entry,
        EditorConsoleGroup? group
    );
}
