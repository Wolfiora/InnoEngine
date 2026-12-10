using System.Threading;

namespace Inno.Editor.Core;

/// <summary>
/// Provides detached language information for an Editor draft.
/// </summary>
/// <remarks>
/// Implement on a registered Editor module whose stable language identifier matches the document snapshot.
/// Analysis runs on the owner thread; results must not carry references to compiler or extension instances.
/// Use built-in or custom <see cref="EditorTextStyle"/> keys to classify source spans.
/// </remarks>
public interface IEditorTextLanguage
{
    /// <summary>
    /// Gets a detached revision for analysis inputs outside the text snapshot.
    /// Providers that only analyze the snapshot may leave it at zero.
    /// </summary>
    long inputRevision => 0;

    /// <summary>
    /// Analyzes the source without editing or saving it.
    /// </summary>
    /// <param name="snapshot">
    /// The detached text revision.
    /// </param>
    /// <param name="cancellationToken">
    /// A token that cancels analysis.
    /// </param>
    /// <returns>
    /// The highlighting, suggestions and diagnostics for this revision.
    /// </returns>
    EditorTextAnalysis Analyze(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    );
}
