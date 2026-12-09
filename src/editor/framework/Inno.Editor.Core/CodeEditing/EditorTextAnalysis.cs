using System.Collections.Generic;

namespace Inno.Editor.Core;

/// <summary>
/// Contains detached language information for the requested revision.
/// </summary>
/// <param name="spans">
/// The syntax highlighting spans.
/// </param>
/// <param name="symbols">
/// The available symbols and suggestions.
/// </param>
/// <param name="diagnostics">
/// The diagnostics in the current source.
/// </param>
public sealed record EditorTextAnalysis(
    IReadOnlyList<EditorTextSpan> spans,
    IReadOnlyList<EditorTextSymbol> symbols,
    IReadOnlyList<EditorTextDiagnostic> diagnostics
);
