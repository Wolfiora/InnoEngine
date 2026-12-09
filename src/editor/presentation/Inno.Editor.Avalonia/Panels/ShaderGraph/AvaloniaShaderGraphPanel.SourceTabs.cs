using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Inno.Core.Execution;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphPanel
{
    private SourceTab[] m_sourceTabs = [];
    private Guid m_sourceDocument;
    private Guid m_sourceRevision;
    private bool m_syncingSource;
    private bool m_sourceReadFailed;
    private string m_sourceLanguage = string.Empty;
    private string m_sourceLanguageFailure = string.Empty;
    private string m_sourceFailure = string.Empty;
    private AssetDraftAssignment? m_pendingSource;

    private void InitializeSourceTabs()
    {
        SourceTabs.SelectionChanged += OnSourceTabChanged;
        SourceText.TextChanging += OnSourceTextChanging;
        SourceText.PropertyChanged += (
            _,
            args
        ) =>
        {
            if (args.Property == IsKeyboardFocusWithinProperty)
            {
                m_refreshShortcuts();
            }
        };
        SourceText.AddHandler(KeyDownEvent, OnSourceKeyDown, RoutingStrategies.Tunnel);
        SaveSource.Click += (
            _,
            _
        ) => QueueSourceCommand(EditorDocumentActionIDs.SAVE);
        ReloadSource.Click += (
            _,
            _
        ) => QueueSourceCommand(EditorDocumentActionIDs.REVERT);
        UndoSource.Click += (
            _,
            _
        ) => QueueSourceCommand(AvaloniaInspector.UNDO);
        RedoSource.Click += (
            _,
            _
        ) => QueueSourceCommand(AvaloniaInspector.REDO);
    }

    private bool OpenSourceTab(Guid document)
    {
        RefreshSourceTabs();
        int index = Array.FindIndex(m_sourceTabs, tab => tab.document == document);
        if (index < 1)
        {
            return false;
        }
        SourceTabs.SelectedIndex = index;
        return true;
    }

    private void ShowGraphTab()
    {
        if (m_sourceTabs.Length != 0)
        {
            SourceTabs.SelectedIndex = 0;
        }
    }

    private void RefreshSourceTabs()
    {
        SourceTab[] tabs =
        [
            new SourceTab(Guid.Empty, "Graph"),
            .. m_interactions.documents.documents
                .Where(static document => document.providerID == ShaderFunctionDocuments.PROVIDER_ID)
                .Select(static document => new SourceTab(document.documentID, document.title))
        ];
        if (!m_sourceTabs.SequenceEqual(tabs))
        {
            m_syncingSource = true;
            m_sourceTabs = tabs;
            SourceTabs.ItemsSource = tabs.Select(static tab => new TabStripItem { Content = tab.title }).ToArray();
            SourceTabs.IsVisible = tabs.Length > 1;
            SourceTabs.SelectedIndex = Math.Max(0, Array.FindIndex(tabs, tab => tab.document == m_sourceDocument));
            m_syncingSource = false;
            OnSourceTabChanged(null, null);
        }
        RefreshSourceText();
    }

    private void OnSourceTabChanged(
        object? sender,
        SelectionChangedEventArgs? args
    ) {
        if (m_syncingSource)
        {
            return;
        }
        int index = SourceTabs.SelectedIndex;
        Guid document = index >= 0 && index < m_sourceTabs.Length ? m_sourceTabs[index].document : Guid.Empty;
        if (document == m_sourceDocument)
        {
            return;
        }
        if (m_pendingSource is { } pending)
        {
            m_enqueue(() => ApplySourceEdit(pending));
            m_pendingSource = null;
        }
        m_sourceDocument = document;
        m_sourceRevision = Guid.Empty;
        m_sourceReadFailed = false;
        m_sourceLanguageFailure = string.Empty;
        m_sourceFailure = string.Empty;
        GraphPage.IsVisible = document == Guid.Empty;
        SourcePage.IsVisible = document != Guid.Empty;
        RefreshSourceText();
    }

    private bool TryGetSourceDraft(
        out ShaderFunctionDocuments documents,
        out AssetDraftDocuments<string>.Draft draft
    ) {
        EditorDocumentContext? document = m_interactions.documents.documents.FirstOrDefault(
            candidate => candidate.documentID == m_sourceDocument && candidate.isProviderAvailable
        );
        if (document is not null && m_interactions.TryGetModule(out ShaderFunctionDocuments? source) && source is not null)
        {
            documents = source;
            draft = source.drafts.GetDraft(document.assetID);
            return true;
        }
        documents = null!;
        draft = null!;
        return false;
    }

    private void RefreshSourceText()
    {
        if (!SourcePage.IsVisible)
        {
            return;
        }
        if (!TryGetSourceDraft(out ShaderFunctionDocuments documents, out AssetDraftDocuments<string>.Draft draft))
        {
            SourceText.IsReadOnly = true;
            SaveSource.IsEnabled = ReloadSource.IsEnabled = UndoSource.IsEnabled = RedoSource.IsEnabled = false;
            SourceStatus.Text = "The ShaderSource document is unavailable.";
            return;
        }
        if (m_sourceRevision != draft.revision && m_pendingSource is null)
        {
            m_sourceRevision = draft.revision;
            m_syncingSource = true;
            try
            {
                string text = documents.drafts.Read(draft.id);
                if (!string.Equals(SourceText.Text, text, StringComparison.Ordinal))
                {
                    SourceText.Text = text;
                }
                m_sourceReadFailed = false;
                ReadSourceLanguage(documents, draft);
            }
            catch (Exception failure) when ((failure is ArgumentException or InvalidOperationException or IOException)
                                            && RetirementPendingException.Find(failure) is null)
            {
                SourceText.Text = string.Empty;
                m_sourceFailure = failure.Message;
                m_sourceReadFailed = true;
            }
            finally
            {
                m_syncingSource = false;
            }
        }
        SourceText.IsReadOnly = draft.readOnly || m_sourceReadFailed;
        SaveSource.IsEnabled = !SourceText.IsReadOnly && (draft.isDirty || m_pendingSource is not null);
        ReloadSource.IsEnabled = !draft.readOnly;
        UndoSource.IsEnabled = m_interactions.history.canUndo;
        RedoSource.IsEnabled = m_interactions.history.canRedo;
        string state = draft.readOnly ? "Read-only" : draft.isDirty ? "Unsaved" : "Saved";
        SourceStatus.Text = string.Join(
            " · ",
            new[] { state, m_sourceLanguage, m_sourceLanguageFailure, draft.error, m_sourceFailure }.Where(static value => value.Length > 0)
        );
    }

    private void ReadSourceLanguage(
        ShaderFunctionDocuments documents,
        AssetDraftDocuments<string>.Draft draft
    ) {
        try
        {
            m_sourceLanguage = documents.ReadLanguage(draft.path);
            m_sourceLanguageFailure = string.Empty;
        }
        catch (Exception failure) when ((failure is InvalidDataException
                                         or NotSupportedException or IOException or UnauthorizedAccessException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            m_sourceLanguage = string.Empty;
            m_sourceLanguageFailure = failure.Message;
        }
    }

    private void OnSourceTextChanging(
        object? sender,
        TextChangingEventArgs args
    ) {
        if (m_syncingSource || !SourcePage.IsVisible || SourceText.IsReadOnly
            || !TryGetSourceDraft(out ShaderFunctionDocuments documents, out AssetDraftDocuments<string>.Draft draft)
        ) {
            return;
        }
        if (m_pendingSource is null)
        {
            m_enqueue(FlushSourceEdit);
        }
        m_pendingSource = documents.drafts.CaptureAssignment(draft.id, SourceText.Text ?? string.Empty, m_sourceRevision);
    }

    private void FlushSourceEdit()
    {
        if (m_pendingSource is { } pending)
        {
            m_pendingSource = null;
            ApplySourceEdit(pending);
        }
    }

    private void ApplySourceEdit(AssetDraftAssignment assignment)
    {
        var edit = new AssetDraftEdit { entries = [assignment] };
        EditorActionResult result = m_interactions.Execute(m_interactions.CreateRequest(ShaderActionIDs.EDIT_SOURCE_TEXT, edit));
        if (assignment.documentID == m_sourceDocument)
        {
            m_sourceFailure = result.succeeded ? string.Empty : result.message;
            if (!result.succeeded)
            {
                m_sourceRevision = Guid.Empty;
            }
        }
    }

    private void QueueSourceCommand(string command)
    {
        Guid document = m_sourceDocument;
        m_enqueue(() =>
        {
            FlushSourceEdit();
            EditorActionRequest request = command switch
            {
                EditorDocumentActionIDs.SAVE => m_interactions.CreateRequest(command, document),
                EditorDocumentActionIDs.REVERT => m_interactions.CreateRequest(command, new[] { document }),
                _ => new EditorActionRequest(command)
            };
            EditorActionResult result = m_interactions.Execute(request);
            if (document == m_sourceDocument)
            {
                m_sourceFailure = result.succeeded ? string.Empty : result.message;
            }
        });
    }

    private void OnSourceKeyDown(
        object? sender,
        KeyEventArgs args
    ) {
        if ((args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
        {
            return;
        }
        string? command = args.Key switch
        {
            Key.S => EditorDocumentActionIDs.SAVE,
            Key.Z when args.KeyModifiers.HasFlag(KeyModifiers.Shift) => AvaloniaInspector.REDO,
            Key.Y => AvaloniaInspector.REDO,
            Key.Z => AvaloniaInspector.UNDO,
            _ => null
        };
        if (command is null)
        {
            return;
        }
        if (command != EditorDocumentActionIDs.SAVE || SaveSource.IsEnabled)
        {
            QueueSourceCommand(command);
        }
        args.Handled = true;
    }

    private readonly record struct SourceTab(
        Guid document,
        string title
    );
}
