using System;
using System.Linq;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Reuses detached language output until the source revision or active language provider changes.
/// </summary>
public sealed class EditorTextAnalysisCache
{
    private readonly EditorTextLanguages m_editorTextLanguages = new();
    private EditorTextSnapshot? m_snapshot;
    private WeakReference<IEditorTextLanguage>? m_provider;
    private long m_inputRevision;

    /// <summary>
    /// Gets the current detached analysis, or null if analysis is unavailable.
    /// </summary>
    public EditorTextAnalysis? analysis { get; private set; }

    /// <summary>
    /// Updates the cached language output on the workspace owner thread.
    /// </summary>
    /// <param name="interactions">
    /// The workspace that owns the current provider.
    /// </param>
    /// <param name="snapshot">
    /// The current revision, or null to clear the cache.
    /// </param>
    /// <returns>
    /// True if the cache was updated; false if its previous output remains current.
    /// </returns>
    public bool Update(
        IEditorInteractionHost interactions,
        EditorTextSnapshot? snapshot
    ) {
        ArgumentNullException.ThrowIfNull(interactions);
        IEditorTextLanguage? provider = snapshot is null
                                        ? null
                                        : m_editorTextLanguages.Find(interactions, snapshot.languageID) as IEditorTextLanguage;
        long inputRevision = provider?.inputRevision ?? 0;
        bool sameProvider = provider is null && m_provider is null;
        if (m_provider?.TryGetTarget(out IEditorTextLanguage? previous) == true)
        {
            sameProvider = ReferenceEquals(previous, provider);
        }
        if (sameProvider && inputRevision == m_inputRevision && snapshot?.documentID == m_snapshot?.documentID
            && snapshot?.revision == m_snapshot?.revision
            && string.Equals(snapshot?.assetPath, m_snapshot?.assetPath, StringComparison.Ordinal)
            && string.Equals(snapshot?.languageID, m_snapshot?.languageID, StringComparison.Ordinal)
        ) {
            return false;
        }

        m_snapshot = null;
        m_provider = null;
        analysis = null;
        if (provider is not null && snapshot is not null)
        {
            EditorTextAnalysis result = provider.Analyze(snapshot, default);
            analysis = new EditorTextAnalysis(result.spans.ToArray(), result.symbols.ToArray(), result.diagnostics.ToArray());
            m_provider = new WeakReference<IEditorTextLanguage>(provider);
        }
        m_snapshot = snapshot;
        m_inputRevision = inputRevision;
        return true;
    }
}
