using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaCodeEditor : UserControl, IDisposable
{
    private readonly EditorTextLanguages m_editorTextLanguages = new();
    private readonly EditorTextDocuments m_editorTextDocuments = new();
    private readonly IEditorInteractionHost m_interactions;
    private readonly Action<Action> m_enqueue;
    private readonly CodeDocumentationCard m_documentationCard;
    private readonly TextDocument m_buffer = new();
    private DocumentItem[] m_items = [];
    private EditorTextSnapshot? m_snapshot;
    private EditorTextSnapshot? m_editBase;
    private string m_editText = string.Empty;
    private string m_failure = string.Empty;
    private Guid m_document;
    private bool m_syncing;
    private bool m_disposed;

    internal AvaloniaCodeEditor(
        IEditorInteractionHost interactions,
        Action<Action> enqueue,
        Action refreshShortcuts
    ) {
        m_interactions = interactions;
        m_enqueue = enqueue;
        InitializeComponent();
        m_documentationCard = new CodeDocumentationCard(FindBrush);
        Code.TextArea.TextView.Bind(FontSizeProperty, CodeZoom.GetObservable(Slider.ValueProperty));
        m_buffer.UndoStack.SizeLimit = 0;
        Code.Document = m_buffer;
        Code.TextChanged += OnTextChanged;
        Code.AddHandler(KeyDownEvent, OnCodeKeyDown, RoutingStrategies.Tunnel);
        Code.PropertyChanged += (
            _,
            args
        ) =>
        {
            if (args.Property == IsKeyboardFocusWithinProperty)
            {
                refreshShortcuts();
            }
        };
        Documents.SelectionChanged += OnDocumentChanged;
        PreviewCode.Click += (
            _,
            _
        ) => QueuePreview();
        AttachedToVisualTree += (
            _,
            _
        ) =>
        {
            KeyModifiers primary = this.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers
                                   ?? KeyModifiers.Control;
            SaveCode.InputGesture = new KeyGesture(Key.S, primary);
            UndoCode.InputGesture = new KeyGesture(Key.Z, primary);
            RedoCode.InputGesture = new KeyGesture(Key.Z, primary | KeyModifiers.Shift);
            ApplyCodeTheme();
        };
        SaveCode.Click += (
            _,
            _
        ) => QueueCommand(EditorDocumentActionIDs.SAVE);
        ReloadCode.Click += (
            _,
            _
        ) => QueueCommand(EditorDocumentActionIDs.REVERT);
        UndoCode.Click += (
            _,
            _
        ) => QueueCommand(AvaloniaInspector.UNDO);
        RedoCode.Click += (
            _,
            _
        ) => QueueCommand(AvaloniaInspector.REDO);
        ExternalCode.Click += OnOpenExternal;
        CompleteCode.Click += (
            _,
            _
        ) =>
        {
            Code.TextArea.Focus();
            QueueCompletion();
        };
        InitializeLanguage();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_disposed = true;
        ClosePreview();
        m_completionIdle.Stop();
        CancelSemantic();
        m_completion?.Close();
    }

    internal bool handlesDocumentShortcuts => Code.IsKeyboardFocusWithin && m_snapshot is not null;

    internal void Advance(Guid openDocument)
    {
        DocumentItem[] items = m_interactions.documents.documents
            .Where(document => m_editorTextDocuments.Find(m_interactions, document) is not null)
            .Select(static document => new DocumentItem(document.documentID, document.title, document.isDirty))
            .ToArray();
        if (!m_items.SequenceEqual(items) || openDocument != Guid.Empty)
        {
            Guid selected = openDocument == Guid.Empty ? m_document : openDocument;
            int index = Array.FindIndex(items, item => item.id == selected);
            m_syncing = true;
            if (!m_items.SequenceEqual(items))
            {
                m_items = items;
                Documents.ItemsSource = items.Select(static item => item.dirty ? $"{item.title} *" : item.title).ToArray();
            }
            Documents.SelectedIndex = items.Length == 0 ? -1 : Math.Max(0, index);
            m_syncing = false;
            SelectDocument();
        }
        RefreshText();
        if (openDocument != Guid.Empty && m_snapshot is not null)
        {
            Code.TextArea.Focus();
        }
    }

    private void OnDocumentChanged(
        object? sender,
        SelectionChangedEventArgs args
    ) {
        if (m_syncing) return;
        SelectDocument();
        RefreshText();
    }

    private void SelectDocument()
    {
        int index = Documents.SelectedIndex;
        Guid selected = index < 0 ? Guid.Empty : m_items[index].id;
        if (selected == m_document) return;

        m_document = selected;
        ClosePreview();
        m_completionIdle.Stop();
        m_completion?.Close();
        m_snapshot = null;
        m_failure = string.Empty;
    }

    private void RefreshText()
    {
        if (m_editBase?.documentID == m_document) return;

        EditorTextSnapshot? snapshot = null;
        EditorDocumentContext? document = FindDocument(m_document);
        UpdatePreviewAvailability(document);
        try
        {
            if (document is not null)
            {
                _ = m_editorTextDocuments.Find(m_interactions, document)?.TryRead(document, out snapshot);
            }
        }
        catch (Exception exception) when (IsDocumentFailure(exception))
        {
            m_failure = exception.Message;
        }
        bool changedDocument = snapshot?.documentID != m_snapshot?.documentID;
        m_snapshot = snapshot;
        if (!string.Equals(m_buffer.Text, snapshot?.text ?? string.Empty, StringComparison.Ordinal))
        {
            m_syncing = true;
            try
            {
                m_buffer.Text = snapshot?.text ?? string.Empty;
            }
            finally
            {
                m_syncing = false;
            }
        }
        if (changedDocument)
        {
            Code.TextArea.Caret.Offset = 0;
        }
        Code.IsReadOnly = snapshot?.isReadOnly != false;
        SaveCode.IsEnabled = snapshot is { isReadOnly: false, isDirty: true };
        ReloadCode.IsEnabled = snapshot is { isReadOnly: false };
        UndoCode.IsEnabled = snapshot is not null && m_interactions.history.canUndo;
        RedoCode.IsEnabled = snapshot is not null && m_interactions.history.canRedo;
        ExternalCode.IsEnabled = snapshot is not null;
        RefreshLanguage(snapshot);
        RefreshLanguageStatus();
    }

    private void RefreshLanguageStatus()
    {
        EditorTextSnapshot? snapshot = m_snapshot;
        string state = snapshot switch
        {
            null => "Open a source file from the asset browser.",
            { isReadOnly: true } => "Read-only",
            { isDirty: true } => "Unsaved",
            _ => "Saved"
        };
        string? languageName = snapshot is null ? null : m_languageName ?? "Plain Text";
        CompleteCode.IsEnabled = !Code.IsReadOnly && (m_semantic is not null || m_colors.analysis is { symbols.Count: > 0 });
        CodeStatus.Text = string.Join(
            " · ",
            new[] { state, languageName, snapshot?.message, m_failure, m_languageStatus }
                .Where(static value => !string.IsNullOrEmpty(value))
        );
    }

    private void OnTextChanged(
        object? sender,
        EventArgs args
    ) {
        if (m_syncing || m_snapshot is not { isReadOnly: false } snapshot) return;
        if (m_semanticCompletionOpen)
        {
            m_completion?.Close();
        }
        if (m_editBase is { } pending && pending.documentID != snapshot.documentID)
        {
            FlushEdit();
        }
        if (m_editBase is null)
        {
            m_enqueue(FlushEdit);
        }
        m_editBase = snapshot;
        m_editText = m_buffer.Text;
    }

    private void FlushEdit()
    {
        if (m_editBase is not { } snapshot) return;
        string text = m_editText;
        m_editBase = null;
        m_editText = string.Empty;

        EditorDocumentContext? document = FindDocument(snapshot.documentID);
        if (document is null) return;

        string failure;
        try
        {
            EditorActionRequest? request = m_editorTextDocuments.Find(m_interactions, document)?.CreateEdit(snapshot, text);
            failure = request is null ? "This source is no longer editable." : Execute(request);
        }
        catch (Exception exception) when (IsDocumentFailure(exception))
        {
            failure = exception.Message;
        }
        if (snapshot.documentID == m_document)
        {
            m_failure = failure;
            RefreshText();
        }
    }

    private void QueueCommand(string command)
    {
        Guid document = m_document;
        if (document == Guid.Empty) return;
        m_enqueue(() =>
        {
            FlushEdit();
            EditorActionRequest request = command switch
            {
                EditorDocumentActionIDs.SAVE => m_interactions.CreateRequest(command, document),
                EditorDocumentActionIDs.REVERT => m_interactions.CreateRequest(command, new[] { document }),
                _ => new EditorActionRequest(command)
            };
            string failure = Execute(request);
            if (document == m_document)
            {
                m_failure = failure;
                RefreshText();
            }
        });
    }

    private string Execute(EditorActionRequest request)
    {
        EditorActionResult result = m_interactions.Execute(request);
        return result.succeeded ? string.Empty : result.message;
    }

    private void OnCodeKeyDown(
        object? sender,
        KeyEventArgs args
    ) {
        if (!handlesDocumentShortcuts) return;

        if (args.Key == Key.Tab && args.KeyModifiers == KeyModifiers.None && m_completion?.CompletionList.SelectedItem is not null)
        {
            m_completion.CompletionList.RequestInsertion(args);
            args.Handled = true;
            return;
        }

        if (args.Key == Key.Space && args.KeyModifiers == KeyModifiers.Control)
        {
            QueueCompletion();
            args.Handled = true;
            return;
        }

        if (args.Key == Key.Escape)
        {
            m_completionIdle.Stop();
            m_completionQueued = false;
            m_completionRequest++;
            StopQuery(ref m_completionCancellation);
        }
        if ((args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;

        string? command = args.Key switch
        {
            Key.S => EditorDocumentActionIDs.SAVE,
            Key.Z when args.KeyModifiers.HasFlag(KeyModifiers.Shift) => AvaloniaInspector.REDO,
            Key.Y => AvaloniaInspector.REDO,
            Key.Z => AvaloniaInspector.UNDO,
            _ => null
        };
        if (command is null) return;

        if (command != EditorDocumentActionIDs.SAVE || SaveCode.IsEnabled || m_editBase is not null)
        {
            QueueCommand(command);
        }
        args.Handled = true;
    }

    private void OnOpenExternal(
        object? sender,
        RoutedEventArgs args
    ) => _ = OpenExternalAsync(m_document);

    private async Task OpenExternalAsync(Guid documentID)
    {
        string failure;
        try
        {
            EditorDocumentContext? document = FindDocument(documentID);
            if (document is null || TopLevel.GetTopLevel(this)?.Launcher is not { } launcher
                || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            ) {
                return;
            }
            AssetPath path = AssetPath.Parse(document.assetPath);
            AssetSourceMount? mount = assets.pipeline.sourceMounts.FirstOrDefault(candidate => candidate.id == path.source);
            string? resolved = mount?.Resolve(path.localPath);
            if (resolved is null)
            {
                throw new IOException("The source mount is unavailable.");
            }
            var file = new FileInfo(resolved);
            if (await launcher.LaunchFileInfoAsync(file).ConfigureAwait(false)) return;

            bool openedFolder = file.Directory is { } folder && await launcher.LaunchDirectoryInfoAsync(folder).ConfigureAwait(false);
            failure = openedFolder
                      ? "No associated editor opened the file. Open it from the source folder."
                      : "Could not open the source file or folder.";
        }
        catch (Exception exception) when (IsDocumentFailure(exception))
        {
            failure = exception.Message;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!m_disposed && documentID == m_document)
            {
                m_failure = failure;
                RefreshText();
            }
        });
    }

    private EditorDocumentContext? FindDocument(Guid id)
        => m_interactions.documents.documents.FirstOrDefault(document => document.documentID == id);

    private static bool IsDocumentFailure(Exception exception)
        => RetirementPendingException.Find(exception) is null
           && exception is (IOException or UnauthorizedAccessException or InvalidOperationException
                            or ArgumentException or FormatException or NotSupportedException);

    private readonly record struct DocumentItem(
        Guid id,
        string title,
        bool dirty
    );
}
