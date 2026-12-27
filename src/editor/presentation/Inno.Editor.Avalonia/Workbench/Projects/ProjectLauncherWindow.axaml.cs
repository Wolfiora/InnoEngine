using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Chooses the project of an Editor started without one: a recent project, or a directory browsed on request.
/// </summary>
internal sealed partial class ProjectLauncherWindow : Window
{
    private readonly RecentProjects m_recent;
    private readonly TaskCompletionSource<string?> m_selection = new();
    private bool m_browsing;

    internal ProjectLauncherWindow(RecentProjects recent)
    {
        m_recent = recent;
        InitializeComponent();
        Icon = App.LoadIcon();
        Version.Text = typeof(ProjectLauncherWindow).Assembly.GetName().Version?.ToString(3);
        Search.TextChanged += (
            _,
            _
        ) => Refresh();
        Open.Click += Browse;
        OpenFirst.Click += Browse;
        Projects.DoubleTapped += (
            _,
            _
        ) => OpenSelected();
        Projects.SelectionChanged += (
            _,
            _
        ) => {
            foreach (Control row in Projects.Items.OfType<Control>())
            {
                row.Classes.Set("selected", ReferenceEquals(row, Projects.SelectedItem));
            }
        };
        Projects.AddHandler(
            KeyDownEvent,
            (
                _,
                e
            ) => {
                if (e.Key == Key.Enter)
                {
                    OpenSelected();
                    e.Handled = true;
                }
            },
            RoutingStrategies.Bubble,
            handledEventsToo: true
        );
        Closed += (
            _,
            _
        ) => m_selection.TrySetResult(null);
        Refresh();
    }

    /// <summary>
    /// Completes with the chosen absolute project directory, or null when the window closes without one.
    /// </summary>
    internal Task<string?> selection => m_selection.Task;

    /// <inheritdoc/>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        (Projects.ItemCount > 0 ? (Control)Projects : OpenFirst).Focus();
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Escape when !string.IsNullOrEmpty(Search.Text):
                Search.Text = null;
                break;
            case Key.Escape:
                Close();
                break;
            case Key.Enter:
                OpenSelected();
                break;
            case Key.Down when Search.IsFocused && Projects.ItemCount > 0:
                Projects.Focus();
                break;
            case Key.Delete or Key.Back when !Search.IsFocused && Projects.SelectedItem is Control { Tag: string project }:
                Remove(project);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Refresh()
    {
        IReadOnlyList<string> projects = m_recent.Read();
        string filter = Search.Text?.Trim() ?? "";
        Projects.Items.Clear();
        foreach (string project in projects)
        {
            if (project.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                Projects.Items.Add(CreateRow(project));
            }
        }
        if (Projects.ItemCount > 0)
        {
            Projects.SelectedIndex = 0;
        }
        RecentView.IsVisible = projects.Count > 0;
        WelcomeView.IsVisible = projects.Count == 0;
        NoMatches.IsVisible = projects.Count > 0 && Projects.ItemCount == 0;
    }

    private Grid CreateRow(string project)
    {
        string name = Path.GetFileName(project) is { Length: > 0 } leaf ? leaf : project;
        var badge = new Border
        {
            Classes = { "project-badge" },
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Child = new TextBlock
            {
                Text = StringInfo.GetNextTextElement(name).ToUpperInvariant(),
                Foreground = Brushes.White,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        badge.Bind(Border.BackgroundProperty, this.GetResourceObservable("EditorProjectBadgeBrush"));
        bool exists = Directory.Exists(project);
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Classes = { "project-path" }, Text = exists ? Abbreviate(project) : $"{Abbreviate(project)} (missing)" }
            }
        };
        var remove = new Button
        {
            Classes = { "toolbar", "icon", "remove" },
            Content = new global::Avalonia.Controls.Shapes.Path
            {
                Classes = { "window-control-icon" },
                Data = Geometry.Parse("M 4 4 L 12 12 M 12 4 L 4 12")
            },
            Focusable = false
        };
        ToolTip.SetTip(remove, "Remove from Recent Projects");
        AutomationProperties.SetName(remove, $"Remove {name} from Recent Projects");
        remove.Click += (
            _,
            _
        ) => Remove(project);
        var row = new Grid
        {
            Tag = project,
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 10,
            Background = Brushes.Transparent,
            Children = { badge, text, remove }
        };
        if (!exists)
        {
            row.Classes.Add("missing");
        }
        Grid.SetColumn(text, 1);
        Grid.SetColumn(remove, 2);
        AutomationProperties.SetName(row, name);
        return row;
    }

    private void OpenSelected()
    {
        if (Projects.SelectedItem is Control { Tag: string project } && Directory.Exists(project))
        {
            Choose(project);
        }
    }

    private void Remove(string project)
    {
        int index = Projects.SelectedIndex;
        m_recent.Remove(project);
        Refresh();
        if (Projects.ItemCount > 0)
        {
            Projects.SelectedIndex = Math.Clamp(index, 0, Projects.ItemCount - 1);
        }
    }

    private async void Browse(
        object? sender,
        RoutedEventArgs args
    ) {
        if (m_browsing)
        {
            return;
        }
        m_browsing = true;
        try
        {
            if (await AvaloniaEditorDesktop.PickProjectDirectoryAsync(this) is { } project)
            {
                Choose(Path.GetFullPath(project));
            }
        }
        catch (InvalidOperationException)
        {
            // The platform returned a location without a local path; the launcher stays open for another choice.
        }
        finally
        {
            m_browsing = false;
        }
    }

    private void Choose(string project)
    {
        m_selection.TrySetResult(project);
        Close();
    }

    private static string Abbreviate(string project)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return !OperatingSystem.IsWindows() && home.Length > 1 && project.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? string.Concat("~", project.AsSpan(home.Length))
            : project;
    }
}
