using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.Core;

/// <summary>
/// Opens asynchronous, position-aware analysis for a detached Editor draft.
/// </summary>
public interface IEditorTextSemanticLanguage : IEditorTextLanguage
{
    /// <summary>
    /// Captures the inputs for the current source on the Editor owner thread.
    /// </summary>
    /// <param name="snapshot">
    /// The source revision to analyze without saving.
    /// </param>
    /// <param name="cancellationToken">
    /// A token that cancels preparation of this revision.
    /// </param>
    /// <returns>
    /// The semantic revision, or null when project context is not available.
    /// </returns>
    Task<IEditorTextSemanticRevision?> OpenAsync(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    );
}
