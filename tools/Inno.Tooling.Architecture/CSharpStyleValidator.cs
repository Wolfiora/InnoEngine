using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Inno.Tooling.Architecture;

internal sealed class CSharpStyleValidator
{
    private readonly EditorPresentationSourceValidator m_presentation = new();
    private readonly StyleEngine m_style = new();

    internal void Validate(
        string relativePath,
        string content,
        SyntaxTree tree,
        ICollection<string> failures,
        ICollection<StyleSuppression>? suppressions = null,
        bool isStyleSelected = true
    ) {
        m_presentation.Validate(relativePath, tree, failures);
        if (isStyleSelected)
        {
            ValidateStyle(relativePath, content, failures, suppressions);
        }
    }

    // Reports each finding of the style rulebook as '<path>:<line>: <rule>: <message>'.
    internal void ValidateStyle(
        string relativePath,
        string content,
        ICollection<string> failures,
        ICollection<StyleSuppression>? suppressions = null
    ) {
        foreach (StyleFinding finding in m_style.Check(relativePath, content, suppressions))
        {
            failures.Add($"{finding.path}:{finding.line}: {finding.rule}: {finding.message}");
        }
    }
}
