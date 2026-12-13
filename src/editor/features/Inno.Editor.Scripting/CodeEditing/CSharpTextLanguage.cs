using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Jobs;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorModule("scripting.csharp-text-language")]
[EditorTextLanguage("inno.csharp", "C#")]
internal sealed class CSharpTextLanguage(AssetPipeline assets) : EditorModule, IEditorTextLanguage, IEditorTextSemanticLanguage
{
    private readonly object m_gate = new();
    private AdhocWorkspace? m_workspace;
    private Solution? m_solution;
    private string m_directory = string.Empty;
    private (long assets, long projection) m_inputs;
    private long m_revision;
    private long m_solutionRevision;
    private bool m_stopped;

    /// <inheritdoc/>
    public long inputRevision
    {
        get
        {
            (long, long) inputs = (assets.revision, File.GetLastWriteTimeUtc(Path.Combine(m_directory, "InnoProject.sln")).Ticks);
            if (m_inputs != inputs)
            {
                m_inputs = inputs;
                m_revision++;
            }
            return m_revision;
        }
    }

    /// <inheritdoc/>
    public Task<IEditorTextSemanticRevision?> OpenAsync(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        AssetPath path = AssetPath.Parse(snapshot.assetPath);
        string? source = assets.sourceMounts.FirstOrDefault(mount => mount.id == path.source)?.Resolve(path.localPath);
        if (source is null)
        {
            return Task.FromResult<IEditorTextSemanticRevision?>(null);
        }
        long revision = inputRevision;
        return JobResourceManager.instance.RunAsync<IEditorTextSemanticRevision?>(() =>
        {
            lock (m_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (m_stopped)
                {
                    return null;
                }
                AdhocWorkspace workspace = m_workspace ??= CSharpScriptWorkspace.Create();
                if (m_solution is null || m_solutionRevision != revision)
                {
                    m_solution = CSharpScriptWorkspace.Read(workspace.CurrentSolution, m_directory, cancellationToken);
                    m_solutionRevision = revision;
                }
                DocumentId? document = m_solution.GetDocumentIdsWithFilePath(source).FirstOrDefault();
                return document is null ? null : new CSharpSemanticRevision(
                    m_solution.WithDocumentText(document, SourceText.From(snapshot.text)).GetDocument(document)!,
                    snapshot
                );
            }
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public EditorTextAnalysis Analyze(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) => AnalyzeSyntax(snapshot, cancellationToken);

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => m_directory = context.projectDirectory;

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        lock (m_gate)
        {
            m_stopped = true;
            m_solution = null;
            m_workspace?.Dispose();
            m_workspace = null;
        }
    }

    internal static EditorTextAnalysis AnalyzeSyntax(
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

    private static EditorTextRange ToRange(TextSpan span) => new(span.Start, span.Length);
}
