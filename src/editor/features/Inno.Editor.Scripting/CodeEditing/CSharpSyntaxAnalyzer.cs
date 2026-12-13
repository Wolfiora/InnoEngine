using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Inno.Editor.Core;

namespace Inno.Editor.Scripting;

/// <summary>
/// Shares immutable parsing options and span conversion between immediate and semantic draft analysis.
/// </summary>
internal sealed class CSharpSyntaxAnalyzer
{
    private readonly CSharpParseOptions m_options = new(LanguageVersion.CSharp14);

    internal EditorTextStyles styles { get; } = new();

    internal EditorTextRange GetRange(TextSpan span) => new(span.Start, span.Length);

    internal EditorTextAnalysis Analyze(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(snapshot.text, m_options, cancellationToken: cancellationToken);
        SyntaxNode root = tree.GetRoot(cancellationToken);
        List<EditorTextSpan> spans = [];
        var symbols = new Dictionary<string, EditorTextSymbol>(StringComparer.Ordinal);
        foreach (SyntaxKind kind in SyntaxFacts.GetKeywordKinds())
        {
            string keyword = SyntaxFacts.GetText(kind);
            symbols.TryAdd(keyword, new EditorTextSymbol(keyword, "C# keyword"));
        }
        foreach (SyntaxToken token in root.DescendantTokens())
        {
            cancellationToken.ThrowIfCancellationRequested();
            SyntaxKind kind = token.Kind();
            if (SyntaxFacts.IsKeywordKind(kind))
            {
                spans.Add(new EditorTextSpan(GetRange(token.Span), styles.keywordStyle));
            }
            else if (kind == SyntaxKind.NumericLiteralToken)
            {
                spans.Add(new EditorTextSpan(GetRange(token.Span), styles.numberStyle));
            }
            else if (token.Parent is LiteralExpressionSyntax or InterpolatedStringTextSyntax or InterpolatedStringExpressionSyntax)
            {
                spans.Add(new EditorTextSpan(GetRange(token.Span), styles.stringStyle));
            }
            else if (!token.IsMissing
                     && kind is (SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken
                                 or SyntaxKind.OpenBracketToken or SyntaxKind.CloseBracketToken
                                 or SyntaxKind.OpenParenToken or SyntaxKind.CloseParenToken)
            ) {
                spans.Add(new EditorTextSpan(GetRange(token.Span), styles.delimiterStyle));
            }
            else if (kind == SyntaxKind.IdentifierToken && token.Parent is
                (VariableDeclaratorSyntax or BaseTypeDeclarationSyntax or MethodDeclarationSyntax or ParameterSyntax)
            ) {
                symbols[token.Text] = new EditorTextSymbol(token.Text, token.Parent.Kind().ToString());
                if (token.Parent is MethodDeclarationSyntax)
                {
                    spans.Add(new EditorTextSpan(GetRange(token.Span), styles.methodStyle));
                }
                else if (token.Parent.Parent?.Parent is FieldDeclarationSyntax)
                {
                    spans.Add(new EditorTextSpan(GetRange(token.Span), styles.fieldStyle));
                }
            }
        }
        foreach (SyntaxTrivia trivia in root.DescendantTrivia())
        {
            cancellationToken.ThrowIfCancellationRequested();
            SyntaxKind kind = trivia.Kind();
            bool isComment = kind is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia;
            bool isDocLine = kind == SyntaxKind.SingleLineDocumentationCommentTrivia;
            if (isComment || isDocLine || kind == SyntaxKind.MultiLineDocumentationCommentTrivia)
            {
                EditorTextStyle style = isComment ? styles.commentStyle : styles.documentationStyle;
                spans.Add(new EditorTextSpan(GetRange(trivia.FullSpan), style));
            }
        }
        EditorTextDiagnostic[] diagnostics = tree.GetDiagnostics(cancellationToken)
            .Where(static item => item.Location.IsInSource && item.Severity >= DiagnosticSeverity.Warning)
            .Select(item => new EditorTextDiagnostic(
                GetRange(item.Location.SourceSpan),
                item.GetMessage(),
                item.Severity == DiagnosticSeverity.Error
            ))
            .ToArray();
        return new(spans, symbols.Values.OrderBy(static item => item.name, StringComparer.Ordinal).ToArray(), diagnostics);
    }
}
