using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaSettingsWindow : Window
{
    private readonly SettingsEditSession m_session;
    private readonly IEditorInteractionHost m_interactions;
    private readonly AvaloniaContentControls m_contentControls;
    private readonly Func<DragEventArgs, Guid?> m_resolveAssetDrag;
    private readonly Action<Action> m_enqueue;
    private readonly TreeView m_navigation = new();
    private readonly TextBlock m_noResults = new() { Classes = { "secondary" }, Text = "No matching settings", Margin = new Thickness(8) };
    private readonly StackPanel m_fields = new() { Classes = { AvaloniaInspectorControls.LABEL_SCOPE }, Spacing = 10 };
    private readonly TextBlock m_error = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button m_apply = new() { Classes = { "accent" }, Content = "Apply" };
    private readonly List<Button> m_resetButtons = [];
    private readonly List<EditorPanelContent> m_extensionFields = [];
    private SettingsPage? m_page;
    private bool m_closed;
    private bool m_acceptedAssetDrop;

    internal AvaloniaSettingsWindow(
        SettingsEditSession session,
        IEditorInteractionHost interactions,
        Func<DragEventArgs, Guid?> resolveAssetDrag,
        Action<Action> enqueue
    ) {
        m_session = session;
        m_interactions = interactions;
        m_contentControls = new AvaloniaContentControls(interactions);
        m_resolveAssetDrag = resolveAssetDrag;
        m_enqueue = enqueue;
        Classes.Add("editor-dialog");
        Title = "Settings";
        Width = 840;
        Height = 600;
        MinWidth = 540;
        MinHeight = 360;
        var navigation = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var search = new TextBox
        {
            PlaceholderText = "Search settings",
            Margin = new Thickness(8)
        };
        AutomationProperties.SetName(search, "Search settings");
        Add(navigation, search, row: 0, column: 0);
        Add(navigation, m_navigation, row: 1, column: 0);
        Add(navigation, m_noResults, row: 1, column: 0);

        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,3*"),
            RowDefinitions = new RowDefinitions("*,Auto,Auto")
        };
        m_navigation.SelectionChanged += (
            _,
            _
        ) =>
        {
            m_page = (m_navigation.SelectedItem as TreeViewItem)?.Tag as SettingsPage;
            RenderPage();
        };
        search.TextChanged += (
            _,
            _
        ) => BuildNavigation(search.Text?.Trim() ?? string.Empty);
        Add(content, new Border { Classes = { "dialog-navigation" }, Child = navigation }, row: 0, column: 0);
        Add(content, new ScrollViewer { Classes = { "dialog-body" }, Content = m_fields }, row: 0, column: 1);
        m_error.Margin = new Thickness(16, 8);
        Grid.SetColumnSpan(m_error, 2);
        Add(content, m_error, row: 1, column: 0);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        var close = new Button { Content = "Close", IsCancel = true };
        close.Click += (
            _,
            _
        ) => Close();
        m_apply.Click += (
            _,
            _
        ) => m_enqueue(Apply);
        buttons.Children.Add(m_apply);
        buttons.Children.Add(close);
        var footer = new Border { Classes = { "dialog-footer" }, Child = buttons };
        Grid.SetColumnSpan(footer, 2);
        Add(content, footer, row: 2, column: 0);
        Content = content;
        AddHandler(DragDrop.DropEvent, OnAssetDrop, RoutingStrategies.Bubble, handledEventsToo: true);
        Closed += (
            _,
            _
        ) =>
        {
            m_closed = true;
            RetireExtensionFields();
            Content = null;
        };
        BuildNavigation(string.Empty);
    }

    internal void SetAssetDragActive(bool dragging)
    {
        if (!IsVisible)
        {
            return;
        }
        // macOS can put the active workbench above its modeless Settings window.
        Topmost = dragging;
        if (!dragging && m_acceptedAssetDrop)
        {
            m_acceptedAssetDrop = false;
            Activate();
        }
    }

    private void OnAssetDrop(
        object? sender,
        DragEventArgs args
    ) => m_acceptedAssetDrop = Topmost && args.Handled && args.DragEffects == DragDropEffects.Copy;

    private void RenderPage()
    {
        RetireExtensionFields();
        m_fields.Children.Clear();
        m_resetButtons.Clear();
        if (m_page is not { } page)
        {
            UpdateButtons();
            return;
        }

        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        heading.Children.Add(new TextBlock
        {
            Text = page.label,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (page.hasSettings)
        {
            heading.Children.Add(CreateResetButton(page, () => m_session.Reset(page)));
        }
        m_fields.Children.Add(heading);
        if (page.description.Length != 0)
        {
            m_fields.Children.Add(new TextBlock
            {
                Classes = { "secondary" },
                Text = page.description,
                TextWrapping = TextWrapping.Wrap
            });
        }
        foreach (SettingsField field in page.settings)
        {
            AddField(field);
        }
        UpdateButtons();
    }

    private void AddField(SettingsField field)
    {
        Control? editor = CreateBuildField(field) ?? CreateProjectField(field) ?? CreateEditorField(field);
        if (editor is null && CreateExtensionField(field) is { } extension)
        {
            var header = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8
            };
            var title = new TextBlock
            {
                Classes = { "inspector-section-title" },
                Text = field.label,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(title, field.description);
            Add(header, title, row: 0, column: 0);
            Add(header, CreateResetButton(field, () => m_session.Reset(field)), row: 0, column: 1);
            m_fields.Children.Add(new StackPanel { Spacing = 4, Children = { header, extension } });
            return;
        }
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*,Auto"), ColumnSpacing = 8 };
        var label = new TextBlock
        {
            Text = field.label,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(label, field.description);
        Add(row, label, row: 0, column: 0);
        if (editor is not null)
        {
            Add(row, editor, row: 0, column: 1);
            Add(row, CreateResetButton(field, () => m_session.Reset(field)), row: 0, column: 2);
        }
        else
        {
            Add(row, new TextBlock { Text = "No editor is registered for this field." }, row: 0, column: 1);
        }
        m_fields.Children.Add(row);
    }

    private Control? CreateExtensionField(SettingsField field)
    {
        if (field.project is { } definition && m_session.GetValue(definition) is ProjectSettingDraft draft)
        {
            if (!m_interactions.TryGetModule(out Inno.Editor.Assets.AssetEditingModule? assets) || assets is null)
            {
                return null;
            }
            AssetSourceStore sources = assets.pipeline.CreateSourceStore();
            return new AvaloniaAssetEditor(
                async (
                    input,
                    cancellationToken
                ) =>
                {
                    Guid revision = draft.revision;
                    AssetEditorPage page = await sources.EditElementAsync(
                        draft.id,
                        draft.typeID,
                        revision,
                        draft.data,
                        false,
                        input,
                        definition.path,
                        cancellationToken: cancellationToken
                    );
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!m_closed && page.replacement is { } replacement
                        && ReferenceEquals(m_session.GetValue(definition), draft)
                        && draft.Replace(revision, replacement)
                    ) {
                        m_session.UpdateDirty(field);
                        UpdateButtons();
                    }
                    return page;
                },
                static (
                    _,
                    _
                ) => null,
                m_resolveAssetDrag,
                () => draft.revision
            );
        }
        var content = new EditorPanelContent();
        AssetDeploymentScope scope;
        if (field.project is { } project)
        {
            project.DescribeContent(content, m_session.GetValue(project));
            scope = AssetDeploymentScope.Runtime;
        }
        else if (field.editor is { } editor)
        {
            editor.DescribeContent(content, m_session.GetValue(editor));
            scope = AssetDeploymentScope.AuthoringOnly;
        }
        else
        {
            return null;
        }

        content.Complete();
        StackPanel controls = m_contentControls.Create(content, m_resolveAssetDrag, scope, Change);
        if (controls.Children.Count == 0)
        {
            content.Retire();
            return null;
        }
        m_extensionFields.Add(content);
        return controls;

        void Change(Action action)
        {
            if (m_closed || !m_extensionFields.Contains(content))
            {
                return;
            }
            action();
            content.Advance();
            m_session.UpdateDirty(field);
            UpdateButtons();
        }
    }

    private void RetireExtensionFields()
    {
        foreach (EditorPanelContent content in m_extensionFields)
        {
            content.Retire();
        }
        m_extensionFields.Clear();
    }

    private Button CreateResetButton(
        object target,
        Action reset
    ) {
        var button = new Button { Content = "Reset", Tag = target };
        button.Click += (
            _,
            _
        ) =>
        {
            reset();
            RenderPage();
        };
        m_resetButtons.Add(button);
        return button;
    }

    private void UpdateButtons()
    {
        m_apply.IsEnabled = m_session.isDirty && m_session.canApply;
        foreach (Button button in m_resetButtons)
        {
            button.IsEnabled = button.Tag switch
            {
                SettingsPage page => m_session.CanReset(page),
                SettingsField field => m_session.CanReset(field),
                _ => false
            };
        }
    }

    private void Apply()
    {
        if (m_closed)
        {
            return;
        }
        try
        {
            _ = m_session.Apply();
            m_error.IsVisible = false;
            RenderPage();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                          or InvalidOperationException or ArgumentException or AggregateException)
        {
            m_error.Text = m_session.isHistoryFaulted
                           ? $"History could not be restored. Restart the Editor. {exception}"
                           : exception.ToString();
            m_error.IsVisible = true;
            UpdateButtons();
        }
    }

    private void BuildNavigation(string query)
    {
        SettingsPage? selection = m_page;
        TreeViewItem? previous = null;
        TreeViewItem? firstEditable = null;
        m_navigation.Items.Clear();
        foreach (SettingsPage page in m_session.pages)
        {
            if (BuildPageItem(page, query, selection, ref previous, ref firstEditable) is { } item)
            {
                m_navigation.Items.Add(item);
            }
        }
        m_noResults.IsVisible = m_navigation.ItemCount == 0;
        m_navigation.SelectedItem = previous ?? firstEditable;
    }

    private TreeViewItem? BuildPageItem(
        SettingsPage page,
        string query,
        SettingsPage? selection,
        ref TreeViewItem? previous,
        ref TreeViewItem? firstEditable
    ) {
        bool pageMatches = page.label.Contains(query, StringComparison.OrdinalIgnoreCase)
                           || page.description.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool fieldMatches = false;
        foreach (SettingsField field in page.settings)
        {
            if (field.label.Contains(query, StringComparison.OrdinalIgnoreCase)
                || field.description.Contains(query, StringComparison.OrdinalIgnoreCase)
            ) {
                fieldMatches = true;
                break;
            }
        }
        var header = new TextBlock
        {
            Text = page.label,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var item = new TreeViewItem { Header = header, Tag = page, IsExpanded = true };
        AutomationProperties.SetName(item, page.label);
        foreach (SettingsPage child in page.children)
        {
            if (BuildPageItem(child, pageMatches ? string.Empty : query, selection, ref previous, ref firstEditable)
                is { } childItem
            ) {
                item.Items.Add(childItem);
            }
        }
        if (!pageMatches && !fieldMatches && item.ItemCount == 0)
        {
            return null;
        }
        if (ReferenceEquals(page, selection))
        {
            previous = item;
        }
        if (page.hasSettings)
        {
            firstEditable ??= item;
        }
        return item;
    }

    private static void Add(
        Grid grid,
        Control control,
        int row,
        int column
    ) {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }
}
