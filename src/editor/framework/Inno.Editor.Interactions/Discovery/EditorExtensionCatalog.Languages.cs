using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Core;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    private sealed class LanguageQueries(
        ScriptAuthoringSession session,
        long generation,
        string id
    ) {
        internal long revision { get; } = generation;

        internal TextRevision Open(EditorTextSnapshot snapshot)
        {
            var draft = new AuthoringText(snapshot.documentID, snapshot.revision, snapshot.assetPath, snapshot.text);
            return new TextRevision(session, revision, id, draft);
        }
    }

    private sealed class ImmediateLanguage(LanguageQueries queries) : IEditorTextLanguage
    {
        /// <inheritdoc/>
        public long inputRevision => queries.revision;

        /// <inheritdoc/>
        public EditorTextAnalysis Analyze(
            EditorTextSnapshot snapshot,
            CancellationToken cancellationToken
        ) => queries.Open(snapshot).AnalyzeAsync(cancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Provides revision queries for semantic providers. Derived providers may add immediate analysis.
    /// </summary>
    private class SemanticLanguage(LanguageQueries queries) : IEditorTextSemanticLanguage
    {
        /// <inheritdoc/>
        public long inputRevision => queries.revision;

        /// <inheritdoc/>
        public Task<IEditorTextSemanticRevision?> OpenAsync(
            EditorTextSnapshot snapshot,
            CancellationToken cancellationToken
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IEditorTextSemanticRevision?>(queries.Open(snapshot));
        }
    }

    private sealed class ProjectLanguage(LanguageQueries queries) : SemanticLanguage(queries), IEditorTextLanguage
    {
        private readonly ImmediateLanguage m_immediate = new(queries);

        /// <inheritdoc/>
        public EditorTextAnalysis Analyze(
            EditorTextSnapshot snapshot,
            CancellationToken cancellationToken
        ) => m_immediate.Analyze(snapshot, cancellationToken);
    }

    private sealed class TextRevision(
        ScriptAuthoringSession session,
        long generation,
        string id,
        AuthoringText draft
    ) : IEditorTextSemanticRevision
    {
        /// <inheritdoc/>
        public async Task<EditorTextAnalysis> AnalyzeAsync(CancellationToken cancellationToken)
        {
            AuthoringAnalysis result = await session.AnalyzeAsync(generation, id, draft, cancellationToken).ConfigureAwait(false);
            return new EditorTextAnalysis(
                result.spans.Select(span => new EditorTextSpan(Range(span.offset, span.length), Style(span.styles))).ToArray(),
                result.symbols.Select(static item => new EditorTextSymbol(item.name, item.description)).ToArray(),
                result.diagnostics.Select(item => new EditorTextDiagnostic(
                    Range(item.offset, item.length),
                    item.message,
                    item.isError
                )).ToArray()
            );
        }

        /// <inheritdoc/>
        public async Task<IReadOnlyList<EditorTextCompletion>> CompleteAsync(
            int offset,
            CancellationToken cancellationToken
        ) {
            AuthoringAnalysis result = await QueryAsync(offset, cancellationToken).ConfigureAwait(false);
            return result.completions.Select(item => new EditorTextCompletion(
                item.label,
                item.description,
                Range(item.offset, item.length),
                item.replacement
            )).ToArray();
        }

        /// <inheritdoc/>
        public async Task<string?> HoverAsync(
            int offset,
            CancellationToken cancellationToken
        ) => (await QueryAsync(offset, cancellationToken).ConfigureAwait(false)).hover;

        private Task<AuthoringAnalysis> QueryAsync(
            int offset,
            CancellationToken cancellationToken
        ) {
            _ = Range(offset, 0);
            return session.AnalyzeAsync(generation, id, draft with { offset = offset }, cancellationToken);
        }

        private EditorTextRange Range(
            int offset,
            int length
        ) {
            if (offset < 0 || length < 0 || length > draft.text.Length - offset)
            {
                throw new InvalidOperationException("The text range is outside the analyzed revision.");
            }
            return new EditorTextRange(offset, length);
        }

        private EditorTextStyle Style(string[] keys)
        {
            EditorTextStyle? result = null;
            for (int index = keys.Length - 1; index >= 0; index--)
            {
                result = new EditorTextStyle(keys[index], result);
            }
            return result ?? throw new InvalidOperationException("A styled range must declare a style key.");
        }
    }
}
