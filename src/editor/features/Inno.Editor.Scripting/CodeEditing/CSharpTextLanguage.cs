using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorModule("scripting.csharp-text-language")]
[EditorTextLanguage("inno.csharp")]
internal sealed class CSharpTextLanguage : EditorModule, IEditorTextLanguage
{
    /// <inheritdoc/>
    public EditorTextAnalysis Analyze(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            snapshot.text,
            new CSharpParseOptions(LanguageVersion.CSharp14),
            cancellationToken: cancellationToken
        );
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
                spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.Keyword));
            }
            else if (kind == SyntaxKind.NumericLiteralToken)
            {
                spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.Number));
            }
            else if (token.Parent is LiteralExpressionSyntax or InterpolatedStringTextSyntax or InterpolatedStringExpressionSyntax)
            {
                spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.String));
            }
            else if (!token.IsMissing
                     && kind is (SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken
                                 or SyntaxKind.OpenBracketToken or SyntaxKind.CloseBracketToken
                                 or SyntaxKind.OpenParenToken or SyntaxKind.CloseParenToken)
            ) {
                spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.Delimiter));
            }
            else if (kind == SyntaxKind.IdentifierToken && token.Parent is
                (VariableDeclaratorSyntax or BaseTypeDeclarationSyntax or MethodDeclarationSyntax or ParameterSyntax)
            ) {
                symbols[token.Text] = new EditorTextSymbol(token.Text, token.Parent.Kind().ToString());
                if (token.Parent is MethodDeclarationSyntax)
                {
                    spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.Method));
                }
                else if (token.Parent.Parent?.Parent is FieldDeclarationSyntax)
                {
                    spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.Field));
                }
            }
        }
        foreach (SyntaxTrivia trivia in root.DescendantTrivia())
        {
            SyntaxKind kind = trivia.Kind();
            bool isComment = kind is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia;
            bool isDocLine = kind == SyntaxKind.SingleLineDocumentationCommentTrivia;
            if (isComment || isDocLine || kind == SyntaxKind.MultiLineDocumentationCommentTrivia)
            {
                EditorTextStyle style = isComment ? EditorTextStyle.Comment : EditorTextStyle.Documentation;
                spans.Add(new EditorTextSpan(ToRange(trivia.FullSpan), style));
            }
        }
        EditorTextDiagnostic[] diagnostics = tree.GetDiagnostics(cancellationToken)
            .Where(static item => item.Location.IsInSource && item.Severity >= DiagnosticSeverity.Warning)
            .Select(static item => new EditorTextDiagnostic(
                ToRange(item.Location.SourceSpan),
                item.GetMessage(),
                item.Severity == DiagnosticSeverity.Error
            ))
            .ToArray();
        return new(spans, symbols.Values.OrderBy(static item => item.name, StringComparer.Ordinal).ToArray(), diagnostics);
    }

    private static EditorTextRange ToRange(TextSpan span) => new(span.Start, span.Length);
}
