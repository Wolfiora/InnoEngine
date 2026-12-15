using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorModule("scripting.csharp-text-language")]
[EditorTextLanguage("inno.csharp", "C#")]
internal sealed class CSharpTextLanguage : EditorModule, IEditorTextLanguage, IEditorTextSemanticLanguage
{
    private static readonly CSharpParseOptions OPTIONS = new(LanguageVersion.CSharp14);

    private AssetPipeline m_assets = null!;
    private LifetimeScope? m_lifetime;
    private CSharpScriptWorkspace? m_workspace;

    /// <inheritdoc/>
    public long inputRevision => workspace.GetRevision(m_assets.revision);

    /// <inheritdoc/>
    public Task<IEditorTextSemanticRevision?> OpenAsync(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(snapshot);
        CSharpScriptWorkspace current = workspace;
        AssetPath path = AssetPath.Parse(snapshot.assetPath);
        string? source = m_assets.sourceMounts.FirstOrDefault(mount => mount.id == path.source)?.Resolve(path.localPath);
        return source is null
               ? Task.FromResult<IEditorTextSemanticRevision?>(null)
               : current.OpenAsync(snapshot, source, current.GetRevision(m_assets.revision), cancellationToken);
    }

    /// <inheritdoc/>
    public EditorTextAnalysis Analyze(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        _ = workspace;
        return AnalyzeSyntax(snapshot, cancellationToken);
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_assets = context.services.Get<AssetPipeline>();
        m_lifetime = new LifetimeScope();
        m_workspace = m_lifetime.Own(new CSharpScriptWorkspace(context.projectDirectory, m_lifetime));
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_workspace = null;
        m_lifetime?.Dispose();
        m_lifetime = null;
    }

    internal static EditorTextRange ToRange(TextSpan span) => new(span.Start, span.Length);

    internal static EditorTextAnalysis AnalyzeSyntax(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(snapshot.text, OPTIONS, cancellationToken: cancellationToken);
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
                spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.KEYWORD));
            }
            else if (kind == SyntaxKind.NumericLiteralToken)
            {
                spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.NUMBER));
            }
            else if (token.Parent is LiteralExpressionSyntax or InterpolatedStringTextSyntax or InterpolatedStringExpressionSyntax)
            {
                spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.STRING));
            }
            else if (!token.IsMissing
                     && kind is (SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken
                                 or SyntaxKind.OpenBracketToken or SyntaxKind.CloseBracketToken
                                 or SyntaxKind.OpenParenToken or SyntaxKind.CloseParenToken)
            ) {
                spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.DELIMITER));
            }
            else if (kind == SyntaxKind.IdentifierToken && token.Parent is
                (VariableDeclaratorSyntax or BaseTypeDeclarationSyntax or MethodDeclarationSyntax or ParameterSyntax)
            ) {
                symbols[token.Text] = new EditorTextSymbol(token.Text, token.Parent.Kind().ToString());
                if (token.Parent is MethodDeclarationSyntax)
                {
                    spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.METHOD));
                }
                else if (token.Parent.Parent?.Parent is FieldDeclarationSyntax)
                {
                    spans.Add(new EditorTextSpan(ToRange(token.Span), EditorTextStyle.FIELD));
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
                EditorTextStyle style = isComment ? EditorTextStyle.COMMENT : EditorTextStyle.DOCUMENTATION;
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

    private CSharpScriptWorkspace workspace => m_workspace ?? throw new ObjectDisposedException(nameof(CSharpTextLanguage));
}
