using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Animation;
using Inno.Editor.Animation;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

using DockEdge = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace : DockPanel, IDisposable
{
    private static readonly Thickness INSET = AvaloniaContentControls.PANEL_CONTENT_INSET;
    private static readonly string[] VIEWS = ["Clip Timeline", "State Machine"];
    private readonly EditorContext m_context;
    private readonly IEditorInteractionHost m_interactions;
    private readonly Func<DragEventArgs, Guid?> m_resolveDrag;
    private readonly Action<AnimationWorkspace, AnimationInspectionTarget?, bool> m_updateInspection;
    private readonly Action<Window, Window> m_showModal;
    private readonly Queue<Action> m_commands = new();
    private readonly ComboBox m_sources = new() { MinWidth = 120, MaxWidth = 235 };
    private readonly ComboBox m_views = new() { ItemsSource = VIEWS, SelectedIndex = 0 };
    private readonly EditorDocumentStatus m_status = new() { IsVisible = false, MaxWidth = 160 };
    private readonly TextBlock m_diagnostic = new() { IsVisible = false, Margin = INSET, TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl m_body = new();
    private EditorDocumentContext? m_document;
    private AnimationDocuments? m_documents;
    private ScenePropertyObservation? m_playbackInterest;
    private AnimationAsset? m_asset;
    private Guid m_requested;
    private Guid m_revision;
    private bool m_refresh = true;
    private bool m_syncingSources;
    private bool m_inspectOnRefresh;

    internal AnimationWorkspace(
        EditorContext context,
        IEditorInteractionHost interactions,
        Func<DragEventArgs, Guid?> resolveDrag,
        Action<AnimationWorkspace, AnimationInspectionTarget?, bool> updateInspection,
        Action<Window, Window> showModal
    ) {
        m_context = context;
        m_interactions = interactions;
        m_resolveDrag = resolveDrag;
        m_updateInspection = updateInspection;
        m_showModal = showModal;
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
                m_commands.Enqueue(() =>
                {
                    SelectDocument(selected.id);
                    m_inspectOnRefresh = true;
                });
            }
        };
        m_views.SelectionChanged += (
            _,
            _
        ) => InspectViewOnRefresh();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        SetDocuments(null);
        ReleaseDraftPresentation();
        SetInspection(null, null, false);
        m_document = null;
    }

    internal AnimationInspectionTarget? inspectionTarget { get; private set; }
    internal AnimationInspection? inspectionContent { get; private set; }
    internal string inspectionTitle => m_document?.title ?? "Animation";

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        ReleasePlaybackInterest();
        base.OnDetachedFromVisualTree(args);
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
                AnimationAsset? previous = m_asset;
                m_asset = documents.Read(document.assetID);
                RebindPinnedBlendChild(previous, m_asset);
                m_revision = draft.revision;
                m_refresh = false;
                Present(m_asset, previous, !draft.readOnly);
            }
            AdvanceClip();
            m_advanceStatePreview?.Invoke();
            m_advancePinnedPreview?.Invoke();
            m_blendPreview?.Advance();
            AdvanceTrackContent();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ShowDiagnostic(error.Message);
        }
    }

    private AnimationEditorMode mode
        => m_views.SelectedIndex == (int)AnimationEditorMode.Timeline
           ? AnimationEditorMode.Timeline
           : m_treeID == Guid.Empty ? AnimationEditorMode.StateMachine : AnimationEditorMode.BlendTree;

    private void InspectViewOnRefresh()
    {
        m_refresh = true;
        m_inspectOnRefresh = true;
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
            m_inspectOnRefresh |= id != Guid.Empty;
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
        ReleaseDraftPresentation();
        m_clipID = Guid.Empty;
        m_clipParentTree = Guid.Empty;
        m_treeID = Guid.Empty;
        m_treeState = Guid.Empty;
        m_playhead = 0;
        m_selectedKey = Guid.Empty;
        m_refresh = true;
        ShowDiagnostic(string.Empty);
    }

    private void Present(
        AnimationAsset asset,
        AnimationAsset? previous,
        bool canEdit
    ) {
        RetireTrackContent();
        ReleaseStatePreview();
        AnimationBlendTree? tree = asset.FindBlendTree(m_treeID);
        if (tree is null)
        {
            m_treeID = Guid.Empty;
            m_treeState = Guid.Empty;
        }
        if (mode != AnimationEditorMode.Timeline)
        {
            ResetClipView();
        }
        if (mode != AnimationEditorMode.StateMachine)
        {
            m_stateInspector = null;
            m_stateEdits = null;
            ReleasePlaybackInterest();
        }
        if (mode != AnimationEditorMode.BlendTree)
        {
            ResetBlendView();
        }
        m_diagnostic.IsVisible = !string.IsNullOrEmpty(m_diagnostic.Text);
        m_body.Content = mode switch
        {
            AnimationEditorMode.StateMachine => StateMachine(asset, canEdit),
            AnimationEditorMode.BlendTree => BlendTree(asset, tree!, previous, canEdit),
            _ => Clips(asset, canEdit)
        };
        m_inspectOnRefresh = false;
    }

    private void QueueEdit(
        AnimationEdit edit,
        Action? onSuccess = null,
        bool keepFieldsOnFailure = false
    ) {
        if (m_document is not { } document)
        {
            return;
        }
        edit.assetID = document.assetID;
        edit.revision = m_revision;
        m_commands.Enqueue(() =>
        {
            if (m_document?.assetID != edit.assetID)
            {
                return;
            }
            EditorActionResult result = m_context.actions.Execute(m_context.actions.CreateRequest("animation/edit", edit));
            if (result.succeeded)
            {
                onSuccess?.Invoke();
            }
            else
            {
                m_graph?.RejectMove();
            }
            ShowDiagnostic(result.succeeded ? string.Empty : result.message);
            m_refresh |= result.succeeded || !keepFieldsOnFailure;
        });
    }

    private void Reset(string message)
    {
        ReleaseDraftPresentation();
        if (inspectionTarget is not null)
        {
            SetInspection(null, null, false);
        }
        m_status.IsVisible = false;
        m_body.Content = new TextBlock { Text = message, Margin = INSET, TextWrapping = TextWrapping.Wrap };
    }

    private void ReleaseDraftPresentation()
    {
        RetireTrackContent();
        ClearPinnedInspection();
        m_commands.Clear();
        m_body.Content = null;
        m_asset = null;
        m_newKey = null;
        m_revision = Guid.Empty;
        ReleaseStatePreview();
        ReleasePlaybackInterest();
        m_stateInspector = null;
        m_stateEdits = null;
        if (m_graphHost is { } host)
        {
            host.Child = null;
        }
        m_graphHost = null;
        m_graph = null;
        ResetBlendView();
        ResetClipView();
        if (inspectionContent is not null)
        {
            SetInspection(inspectionTarget, null, false);
        }
        m_refresh = true;
    }

    private void ReleasePlaybackInterest()
    {
        m_playbackInterest?.Dispose();
        m_playbackInterest = null;
    }

    private void ReleaseStatePreview()
    {
        m_advanceStatePreview = null;
        m_statePreview?.Dispose();
        m_statePreview = null;
    }

    private void ShowDiagnostic(string message)
    {
        m_diagnostic.Text = message;
        m_diagnostic.IsVisible = !string.IsNullOrWhiteSpace(message);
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

    private static WrapPanel CanvasToolbar(params Control[] controls)
    {
        WrapPanel tools = Row(controls);
        tools.HorizontalAlignment = HorizontalAlignment.Left;
        tools.VerticalAlignment = VerticalAlignment.Top;
        tools.Margin = new Thickness(6);
        tools.ItemSpacing = 4;
        return tools;
    }

    private static Button BackButton(
        string title,
        Action clicked
    ) {
        Button button = Button(title, clicked);
        button.Content = EditorIcon.Label(EditorIcon.CHEVRON_LEFT, title);
        AutomationProperties.SetName(button, $"Back to {title}");
        return button;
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

    private static Control ReadOnlyField(
        string label,
        string value
    ) => Field(label, AvaloniaInspectorControls.CreatePropertyLabel(value, value));

    private sealed record Choice<T>(
        T id,
        string label
    ) {
        /// <inheritdoc/>
        public override string ToString() => label;
    }
}
