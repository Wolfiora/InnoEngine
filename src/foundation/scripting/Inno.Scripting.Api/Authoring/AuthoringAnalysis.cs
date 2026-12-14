namespace Inno.Scripting.Api;

/// <summary>
/// Carries text presentation data for the requested revision and caret.
/// </summary>
/// <param name="symbols">
/// Symbols available in this document.
/// </param>
/// <param name="spans">
/// Styled token ranges.
/// </param>
/// <param name="diagnostics">
/// Problems detected in the draft.
/// </param>
/// <param name="completions">
/// Suggested replacements at the caret.
/// </param>
/// <param name="hover">
/// Information at the requested character, if available.
/// </param>
public sealed record AuthoringAnalysis(
    AuthoringSymbol[] symbols,
    AuthoringTextSpan[] spans,
    AuthoringTextDiagnostic[] diagnostics,
    AuthoringCompletion[] completions,
    string? hover
);
