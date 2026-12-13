using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using Inno.Core.Jobs;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaCodeEditor
{
    private SemanticRequest? m_semantic;
    private int m_completionRequest;
    private int m_hoverOffset = -1;
    private CancellationTokenSource? m_completionCancellation;
    private CancellationTokenSource? m_hoverCancellation;

    private void RefreshSemantic(
        EditorTextSnapshot snapshot,
        IEditorTextSemanticLanguage provider
    ) {
        long revision = provider.inputRevision;
        if (m_semantic is { } current && current.snapshot.revision == snapshot.revision
            && current.snapshot.documentID == snapshot.documentID && current.inputRevision == revision
            && string.Equals(current.snapshot.assetPath, snapshot.assetPath, StringComparison.Ordinal)
            && string.Equals(current.snapshot.languageID, snapshot.languageID, StringComparison.Ordinal)
            && current.provider.TryGetTarget(out IEditorTextSemanticLanguage? previous) && ReferenceEquals(previous, provider)
        ) {
            return;
        }
        bool changedSource = m_semantic is not { } previousRequest || previousRequest.snapshot.documentID != snapshot.documentID;
        CancelSemantic();
        if (changedSource)
        {
            PublishAnalysis(null, null);
        }
        var request = new SemanticRequest(snapshot, provider, revision);
        m_semantic = request;
        RefreshLanguageStatus();
        _ = m_interactions.TryGetModule(out EditorSettings? settings);
        _ = AnalyzeSemanticAsync(request, CodeAnalysisDelaySetting.Get(settings));
    }

    private async Task AnalyzeSemanticAsync(
        SemanticRequest request,
        int delayMilliseconds
    ) {
        try
        {
            await Task.Delay(delayMilliseconds, request.token).ConfigureAwait(false);
            Task<IEditorTextSemanticRevision?> work = await Dispatcher.UIThread.InvokeAsync<Task<IEditorTextSemanticRevision?>>(
                request.OpenAsync,
                DispatcherPriority.Background,
                request.token
            );
            IEditorTextSemanticRevision? revision = await work.ConfigureAwait(false);
            EditorTextAnalysis? analysis = null;
            if (revision is not null)
            {
                analysis = await JobResourceManager.instance.RunIOAsync(
                    () => revision.AnalyzeAsync(request.token),
                    request.token
                ).ConfigureAwait(false);
            }
            else if (request.provider.TryGetTarget(out IEditorTextSemanticLanguage? provider) && provider is IEditorTextLanguage syntax)
            {
                analysis = await JobResourceManager.instance.RunAsync(
                    () => syntax.Analyze(request.snapshot, request.token),
                    request.token
                ).ConfigureAwait(false);
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (analysis is not null && IsCurrent(request))
                {
                    PublishSemanticAnalysis(analysis, request.snapshot.text);
                }
            });
        }
        catch (OperationCanceledException) when (request.token.IsCancellationRequested) {}
        catch (Exception failure) when (IsDocumentFailure(failure))
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (IsCurrent(request))
                {
                    m_languageStatus = failure.Message;
                    RefreshText();
                }
            });
        }
    }

    private async Task ShowSemanticCompletionAsync(
        SemanticRequest request,
        int offset,
        int sequence
    ) {
        StopQuery(ref m_completionCancellation);
        m_completionCancellation = CancellationTokenSource.CreateLinkedTokenSource(request.token);
        CancellationToken token = m_completionCancellation.Token;
        try
        {
            IEditorTextSemanticRevision? revision = await request.OpenAsync().WaitAsync(token).ConfigureAwait(false);
            IReadOnlyList<EditorTextCompletion>? items = revision is null ? null : await JobResourceManager.instance.RunIOAsync(
                () => revision.CompleteAsync(offset, token),
                token
            ).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                if (!token.IsCancellationRequested && IsCurrent(request) && sequence == m_completionRequest
                    && offset == Code.CaretOffset && handlesDocumentShortcuts
                ) {
                    if (items is null)
                    {
                        ShowCompletion();
                    }
                    else
                    {
                        PresentSemanticCompletion(request.snapshot, items, offset);
                    }
                }
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) {}
        catch (Exception failure) when (IsDocumentFailure(failure)) {}
    }

    private void PresentSemanticCompletion(
        EditorTextSnapshot snapshot,
        IReadOnlyList<EditorTextCompletion> items,
        int offset
    ) {
        EditorTextCompletion? first = items.FirstOrDefault(item => (
            item.range.offset >= 0 && item.range.offset <= offset
            && item.range.offset + item.range.length >= offset && item.range.offset + item.range.length <= m_buffer.TextLength
        ));
        if (first is null)
        {
            return;
        }
        EditorTextRange range = first.range;
        ShowCompletion(
            range.offset,
            range.offset + range.length,
            m_buffer.GetText(range.offset, offset - range.offset),
            items.Where(item => item.range == range).Select(item => new CodeCompletionItem(
                new EditorTextSymbol(item.label, item.description),
                CreateCodeDocumentation,
                segment => CommitCompletion(snapshot, item, segment)
            )),
            semantic: true
        );
    }

    private void CommitCompletion(
        EditorTextSnapshot snapshot,
        EditorTextCompletion item,
        ISegment segment
    ) {
        if (Code.IsReadOnly || m_document != snapshot.documentID || !string.Equals(m_buffer.Text, snapshot.text, StringComparison.Ordinal))
        {
            return;
        }
        EditorTextEdit[] edits = item.edits.Count == 0
                                 ? [new EditorTextEdit(new EditorTextRange(segment.Offset, segment.Length), item.replacement)]
                                 : item.edits.OrderByDescending(static edit => edit.range.offset).ToArray();
        int bound = m_buffer.TextLength;
        foreach (EditorTextEdit edit in edits)
        {
            if (edit.range.offset < 0 || edit.range.length < 0 || edit.range.offset > bound
                || edit.range.length > bound - edit.range.offset
            ) {
                return;
            }
            bound = edit.range.offset;
        }

        TextAnchor caret = m_buffer.CreateAnchor(segment.EndOffset);
        caret.MovementType = AnchorMovementType.AfterInsertion;
        caret.SurviveDeletion = true;
        using (m_buffer.RunUpdate())
        {
            foreach (EditorTextEdit edit in edits)
            {
                m_buffer.Replace(edit.range.offset, edit.range.length, edit.replacement);
            }
        }
        if (item.selection is { offset: >= 0, length: >= 0 } selection && selection.offset <= m_buffer.TextLength
            && selection.length <= m_buffer.TextLength - selection.offset
        ) {
            Code.CaretOffset = selection.offset + selection.length;
            Code.Select(selection.offset, selection.length);
        }
        else
        {
            Code.CaretOffset = caret.Offset;
        }
    }

    private void RequestSemanticHover(
        SemanticRequest request,
        int offset
    ) {
        int start = offset;
        while (start > 0 && IsIdentifier(m_buffer.GetCharAt(start - 1)))
        {
            start--;
        }
        if (start == m_hoverOffset)
        {
            return;
        }
        m_hoverOffset = start;
        SetCodeHover(null);
        StopQuery(ref m_hoverCancellation);
        m_hoverCancellation = CancellationTokenSource.CreateLinkedTokenSource(request.token);
        _ = ShowSemanticHoverAsync(request, start, m_hoverCancellation.Token);
    }

    private async Task ShowSemanticHoverAsync(
        SemanticRequest request,
        int offset,
        CancellationToken cancellationToken
    ) {
        try
        {
            IEditorTextSemanticRevision? revision = await request.OpenAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            string? text = revision is null ? null : await JobResourceManager.instance.RunIOAsync(
                () => revision.HoverAsync(offset, cancellationToken),
                cancellationToken
            ).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                if (!cancellationToken.IsCancellationRequested && IsCurrent(request) && offset == m_hoverOffset)
                {
                    SetCodeHover(revision is null && m_colors.analysis is { } analysis ? FindSymbol(analysis, offset) : text);
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {}
        catch (Exception failure) when (IsDocumentFailure(failure)) {}
    }

    private bool IsCurrent(SemanticRequest request)
        => !m_disposed && !request.token.IsCancellationRequested && ReferenceEquals(m_semantic, request)
           && m_editBase is null && m_document == request.snapshot.documentID
           && request.provider.TryGetTarget(out IEditorTextSemanticLanguage? provider)
           && m_editorTextLanguages.IsCurrent(m_interactions, m_snapshot, request.snapshot, provider, request.inputRevision);

    private void CancelSemantic()
    {
        if (m_semantic is not { } request)
        {
            return;
        }
        m_semantic = null;
        m_hoverOffset = -1;
        StopQuery(ref m_completionCancellation);
        StopQuery(ref m_hoverCancellation);
        request.Cancel();
    }

    private static void StopQuery(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source?.Dispose();
        source = null;
    }

    private sealed class SemanticRequest
    {
        private readonly CancellationTokenSource m_cancellation = new();
        private Task<IEditorTextSemanticRevision?>? m_work;

        internal SemanticRequest(
            EditorTextSnapshot snapshot,
            IEditorTextSemanticLanguage provider,
            long inputRevision
        ) {
            this.snapshot = snapshot;
            this.provider = new WeakReference<IEditorTextSemanticLanguage>(provider);
            this.inputRevision = inputRevision;
            this.token = m_cancellation.Token;
        }

        internal EditorTextSnapshot snapshot { get; }
        internal WeakReference<IEditorTextSemanticLanguage> provider { get; }
        internal long inputRevision { get; }
        internal CancellationToken token { get; }

        internal Task<IEditorTextSemanticRevision?> OpenAsync()
            => m_work ??= provider.TryGetTarget(out IEditorTextSemanticLanguage? language)
                          ? language.OpenAsync(snapshot, token)
                          : Task.FromResult<IEditorTextSemanticRevision?>(null);

        internal void Cancel()
        {
            m_cancellation.Cancel();
            m_cancellation.Dispose();
        }
    }
}
