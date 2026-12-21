using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

internal abstract class SourceQuery<TResult>(
    CSharpTextLanguage language,
    IEditorInteractionHost interactions
) : EditorQuery<SourcePosition, SourceResults<TResult>>
{
    private readonly EditorTextDocuments m_text = new();
    private readonly Dictionary<(Guid document, Guid revision, int offset, long inputs), Task<IReadOnlyList<TResult>>> m_jobs = [];
    private readonly CancellationTokenSource m_lifetime = new();

    /// <inheritdoc/>
    protected override SourceResults<TResult> Capture(EditorQueryContext<SourcePosition> context)
    {
        SourcePosition point = context.argument;
        EditorDocumentContext? document = interactions.documents.documents.FirstOrDefault(item => item.documentID == point.documentID);
        if (document is null || m_text.Find(interactions, document) is not { } provider
            || !provider.TryRead(document, out EditorTextSnapshot? snapshot) || snapshot.languageID != "inno.csharp"
            || snapshot.revision != point.revision || point.offset < 0 || point.offset > snapshot.text.Length
        ) {
            throw new ArgumentException("Supply a current C# document ID, revision and valid UTF-16 offset.");
        }
        (Guid, Guid, int, long) key = (point.documentID, point.revision, point.offset, language.inputRevision);
        if (!m_jobs.TryGetValue(key, out Task<IReadOnlyList<TResult>>? task))
        {
            if (m_jobs.Count >= 16)
            {
                KeyValuePair<(Guid, Guid, int, long), Task<IReadOnlyList<TResult>>> completed = m_jobs.FirstOrDefault(
                    pair => pair.Value.IsCompleted
                );
                if (completed.Value is null)
                {
                    throw new InvalidOperationException("All language query slots are occupied.");
                }
                m_jobs.Remove(completed.Key);
            }
            task = ReadAsync(snapshot, point.offset, m_lifetime.Token);
            m_jobs.Add(key, task);
        }
        if (!task.IsCompleted)
        {
            return new SourceResults<TResult>(snapshot.revision, true, []);
        }
        if (!task.IsCompletedSuccessfully)
        {
            m_jobs.Remove(key);
        }
        IReadOnlyList<TResult> results = task.GetAwaiter().GetResult();
        return new SourceResults<TResult>(snapshot.revision, false, results.Skip(context.offset).Take(context.count).ToArray());
    }

    /// <inheritdoc/>
    protected override void OnDispose()
    {
        m_lifetime.Cancel();
        m_lifetime.Dispose();
        m_jobs.Clear();
    }

    /// <summary>
    /// Reads one semantic result set from a pinned draft.
    /// </summary>
    /// <param name="revision">
    /// The semantic model for this version of the document.
    /// </param>
    /// <param name="offset">
    /// Zero-based UTF-16 offset in the draft.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels work when the query generation retires.
    /// </param>
    /// <returns>
    /// Detached results for the requested position.
    /// </returns>
    protected abstract Task<IReadOnlyList<TResult>> ReadAsync(
        CSharpSemanticRevision revision,
        int offset,
        CancellationToken cancellationToken
    );

    private async Task<IReadOnlyList<TResult>> ReadAsync(
        EditorTextSnapshot snapshot,
        int offset,
        CancellationToken cancellationToken
    ) {
        if (await language.OpenAsync(snapshot, cancellationToken).ConfigureAwait(false) is not CSharpSemanticRevision revision)
        {
            throw new InvalidOperationException("The document is outside the current script workspace.");
        }
        return await ReadAsync(revision, offset, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed record SourceResults<TResult>(
    Guid revision,
    bool pending,
    TResult[] items
);
