using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Animation;
using Inno.Editor.Animation;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

using DockEdge = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace : DockPanel, IDisposable
{
    private static readonly Thickness INSET = AvaloniaContentControls.PANEL_CONTENT_INSET;
    private static readonly string[] VIEWS = ["Clip Timeline", "State Machine", "Blend Trees"];
    private readonly EditorContext m_context;
    private readonly IEditorInteractionHost m_interactions;
    private readonly Func<DragEventArgs, Guid?> m_resolveDrag;
    private readonly Queue<Action> m_commands = new();
    private readonly ComboBox m_sources = new() { MinWidth = 120, MaxWidth = 235 };
    private readonly ComboBox m_views = new() { ItemsSource = VIEWS, SelectedIndex = 0 };
    private readonly EditorDocumentStatus m_status = new() { IsVisible = false, MaxWidth = 160 };
    private readonly TextBlock m_diagnostic = new() { IsVisible = false, Margin = INSET, TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl m_body = new();
    private EditorDocumentContext? m_document;
    private AnimationDocuments? m_documents;
    private AnimationAsset? m_asset;
    private Guid m_requested;
    private Guid m_revision;
    private bool m_refresh = true;
    private bool m_syncingSources;

    internal AnimationWorkspace(
        EditorContext context,
        IEditorInteractionHost interactions,
        Func<DragEventArgs, Guid?> resolveDrag
    ) {
        m_context = context;
        m_interactions = interactions;
        m_resolveDrag = resolveDrag;
        var tools = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { Row(m_sources, m_views), m_status }
        };
        Grid.SetColumn(m_status, 1);
        var header = new Border { Classes = { "editor-panel" }, Padding = new Thickness(INSET.Left, 4), Child = tools };
        SetDock(header, DockEdge.Top);
        SetDock(m_diagnostic, DockEdge.Bottom);
        Children.Add(header);
        Children.Add(m_diagnostic);
        Children.Add(m_body);

        m_sources.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (!m_syncingSources && m_sources.SelectedItem is Choice<Guid> selected)
            {
                m_commands.Enqueue(() => SelectDocument(selected.id));
            }
        };
        m_views.SelectionChanged += (
            _,
            _
        ) => m_refresh = true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        SetDocuments(null);
        RetireTrackContent();
        ResetClipView();
        m_commands.Clear();
    }

    internal void Advance()
    {
        if (!m_context.modules.TryGet(out AnimationDocuments? documents))
        {
            SetDocuments(null);
            Reset("Animation authoring is unavailable.");
            return;
        }
        SetDocuments(documents);
        try
        {
            RefreshSources(documents.requestedAssetID);
            while (m_commands.TryDequeue(out Action? command))
            {
                command();
            }
            AdvanceTrackContent();
            if (m_document is not { } document)
            {
                Reset("Open or create an Animation from the File Browser.");
                return;
            }

            AssetDraftDocuments<AnimationAsset>.Draft draft = documents.drafts.GetDraft(document.assetID);
            string status = draft switch
            {
                _ when !string.IsNullOrEmpty(draft.error) => draft.error,
                { isDirty: true } => "Unsaved changes",
                { readOnly: true } => "Read-only",
                _ => "Saved"
            };
            m_status.Present(status, draft.isDirty);
            m_status.IsVisible = true;
            if (m_refresh || m_revision != draft.revision)
            {
                m_asset = documents.Read(document.assetID);
                m_revision = draft.revision;
                m_refresh = false;
                Present(m_asset, !draft.readOnly);
            }
            AdvanceClip();
            AdvanceStatePreview();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ShowDiagnostic(error.Message);
        }
    }

    private void SetDocuments(AnimationDocuments? documents)
    {
        if (ReferenceEquals(m_documents, documents))
        {
            return;
        }
        if (m_documents is not null)
        {
            m_documents.trackEditorsChanged -= TrackEditorsChanged;
        }
        m_documents = documents;
        if (documents is not null)
        {
            documents.trackEditorsChanged += TrackEditorsChanged;
        }
        TrackEditorsChanged();
    }

    private void RefreshSources(Guid requested)
    {
        Choice<Guid>[] choices = m_context.documents.documents
            .Where(static document => document.isProviderAvailable && document.providerID == AnimationDocuments.PROVIDER_ID)
            .Select(static document => new Choice<Guid>(document.documentID, document.title))
            .ToArray();
        if (requested != m_requested)
        {
            m_requested = requested;
            Guid id = m_context.documents.documents.FirstOrDefault(document => document.assetID == requested)?.documentID
                      ?? Guid.Empty;
            SelectDocument(id);
        }
        if (m_document is null || !choices.Any(choice => choice.id == m_document.documentID))
        {
            SelectDocument(choices.LastOrDefault()?.id ?? Guid.Empty);
        }
        if (m_sources.ItemsSource is Choice<Guid>[] current && choices.SequenceEqual(current)
            && (m_sources.SelectedItem as Choice<Guid>)?.id == m_document?.documentID
        ) {
            return;
        }
        m_syncingSources = true;
        m_sources.ItemsSource = choices;
        m_sources.SelectedItem = choices.FirstOrDefault(choice => choice.id == m_document?.documentID);
        m_syncingSources = false;
    }

    private void SelectDocument(Guid documentID)
    {
        if (m_document?.documentID == documentID)
        {
            return;
        }
        m_document = m_context.documents.documents.FirstOrDefault(document => document.documentID == documentID);
        m_commands.Clear();
        m_asset = null;
        m_revision = Guid.Empty;
        m_graph = null;
        m_clipID = Guid.Empty;
        m_treeID = Guid.Empty;
        m_playhead = 0;
        m_selectedKey = Guid.Empty;
        ResetClipView();
        m_refresh = true;
        ShowDiagnostic(string.Empty);
    }

    private void Present(
        AnimationAsset asset,
        bool canEdit
    ) {
        RetireTrackContent();
        if (m_views.SelectedIndex != 0)
        {
            ResetClipView();
        }
        m_diagnostic.IsVisible = !string.IsNullOrEmpty(m_diagnostic.Text);
        m_body.Content = m_views.SelectedIndex switch
        {
            1 => StateMachine(asset, canEdit),
            2 => BlendTrees(asset, canEdit),
            _ => Clips(asset, canEdit)
        };
    }

    private void QueueEdit(AnimationEdit edit)
    {
        if (m_document is not { } document)
        {
            return;
        }
        edit.assetID = document.assetID;
        edit.revision = m_revision;
        m_commands.Enqueue(() =>
        {
            EditorActionResult result = m_context.actions.Execute(m_context.actions.CreateRequest("animation/edit", edit));
            if (!result.succeeded)
            {
                m_graph?.RejectMove();
            }
            ShowDiagnostic(result.succeeded ? string.Empty : result.message);
            m_refresh = true;
        });
    }

    private void Reset(string message)
    {
        RetireTrackContent();
        ResetClipView();
        m_status.IsVisible = false;
        m_body.Content = new TextBlock { Text = message, Margin = INSET, TextWrapping = TextWrapping.Wrap };
    }

    private void ShowDiagnostic(string message)
    {
        m_diagnostic.Text = message;
        m_diagnostic.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private static Control Split(
        Control upper,
        Control lower
    ) {
        var grid = new Grid { RowDefinitions = new RowDefinitions("3*,5,2*") };
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(splitter, 1);
        var scroll = new ScrollViewer { Content = lower, Padding = INSET, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2);
        grid.Children.Add(upper);
        grid.Children.Add(splitter);
        grid.Children.Add(scroll);
        return grid;
    }

    private static WrapPanel Row(params Control[] controls)
    {
        var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (Control control in controls)
        {
            row.Children.Add(control);
        }
        return row;
    }

    private static StackPanel Column(params Control[] controls)
    {
        var column = new StackPanel { Spacing = 8 };
        foreach (Control control in controls)
        {
            column.Children.Add(control);
        }
        return column;
    }

    private static Button Button(
        string title,
        Action clicked
    ) {
        var button = new Button { Content = title };
        button.Click += (
            _,
            _
        ) => clicked();
        return button;
    }

    private static Button Menu(
        string title,
        params Control[] items
    ) => new() { Content = title, Flyout = new Flyout { Content = Column(items) } };

    private static ComboBox Picker<T>(
        IEnumerable<Choice<T>> values,
        T active
    ) {
        Choice<T>[] choices = values.ToArray();
        return new ComboBox
        {
            ItemsSource = choices,
            SelectedItem = choices.FirstOrDefault(choice => EqualityComparer<T>.Default.Equals(choice.id, active)),
            MinWidth = 110
        };
    }

    private static Control Field(
        string label,
        Control editor
    ) => AvaloniaInspectorControls.CreatePropertyRow(label, editor);

    private sealed record Choice<T>(
        T id,
        string label
    ) {
        /// <inheritdoc/>
        public override string ToString() => label;
    }
}
