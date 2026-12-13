namespace Inno.Scripting.Api;

/// <summary>
/// Computes completions from a detached text revision.
/// </summary>
public interface IAuthoringLanguage
{
    /// <summary>
    /// Gets the language identity for this generation.
    /// </summary>
    AuthoringLanguage language { get; }

    /// <summary>
    /// Analyzes a draft without mutating its document.
    /// </summary>
    /// <param name="document">
    /// The requested text revision.
    /// </param>
    /// <returns>
    /// Detached analysis for the requested revision and caret.
    /// </returns>
    AuthoringAnalysis Analyze(AuthoringText document);
}
