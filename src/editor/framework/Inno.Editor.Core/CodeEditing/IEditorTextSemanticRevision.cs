using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.Core;

/// <summary>
/// Provides background language queries over one immutable draft revision.
/// </summary>
public interface IEditorTextSemanticRevision
{
    /// <summary>
    /// Analyzes the highlights and diagnostics of this revision.
    /// </summary>
    /// <param name="cancellationToken">
    /// A token that cancels the query.
    /// </param>
    /// <returns>
    /// Detached highlighting spans and diagnostics.
    /// </returns>
    Task<EditorTextAnalysis> AnalyzeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Finds completion suggestions at a caret offset.
    /// </summary>
    /// <param name="offset">
    /// The zero-based caret position in this revision.
    /// </param>
    /// <param name="cancellationToken">
    /// A token that cancels the query.
    /// </param>
    /// <returns>
    /// Detached suggestions and their edits.
    /// </returns>
    Task<IReadOnlyList<EditorTextCompletion>> CompleteAsync(
        int offset,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets information for the symbol at a source position.
    /// </summary>
    /// <param name="offset">
    /// The zero-based source position in this revision.
    /// </param>
    /// <param name="cancellationToken">
    /// A token that cancels the query.
    /// </param>
    /// <returns>
    /// Detached information or null if the position has no information.
    /// </returns>
    Task<string?> HoverAsync(
        int offset,
        CancellationToken cancellationToken
    );
}
