using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.QuickInfo;
using Microsoft.CodeAnalysis.Text;
using Inno.Editor.Core;

namespace Inno.Editor.Scripting;

internal sealed class CSharpSemanticRevision(
    Document document,
    EditorTextSnapshot snapshot,
    CSharpScriptWorkspace workspace
) : IEditorTextSemanticRevision
{
    /// <inheritdoc/>
    public Task<EditorTextAnalysis> AnalyzeAsync(CancellationToken cancellationToken)
        => workspace.RunAsync(AnalyzeDraftAsync, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<EditorTextCompletion>> CompleteAsync(
        int offset,
        CancellationToken cancellationToken
    ) => workspace.RunAsync(token => CompleteDraftAsync(offset, token), cancellationToken);

    /// <inheritdoc/>
    public Task<string?> HoverAsync(
        int offset,
        CancellationToken cancellationToken
    ) => workspace.RunAsync(token => ReadHoverAsync(offset, token), cancellationToken);

    internal Task<IReadOnlyList<SourceDefinition>> FindDefinitionsAsync(
        int offset,
        CancellationToken cancellationToken
    ) => workspace.RunAsync(token => ResolveAsync(offset, token), cancellationToken);

    private async ValueTask<IReadOnlyList<SourceDefinition>> ResolveAsync(
        int offset,
        CancellationToken cancellationToken
    ) {
        SemanticModel model = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        SyntaxNode root = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        SyntaxNode? node = root.FindToken(offset).Parent;
        ISymbol? symbol = node is null ? null : model.GetSymbolInfo(node, cancellationToken).Symbol
                                                ?? model.GetDeclaredSymbol(node, cancellationToken);
        if (symbol is IAliasSymbol alias) symbol = alias.Target;
        if (symbol is null) return [];
        return symbol.OriginalDefinition.Locations.Where(location => location.IsInSource)
            .Select(location => new SourceDefinition(
                location.SourceTree!.FilePath,
                location.SourceSpan.Start,
                location.SourceSpan.Length
            ))
            .ToArray();
    }

    private async ValueTask<EditorTextAnalysis> AnalyzeDraftAsync(CancellationToken cancellationToken)
    {
        EditorTextAnalysis syntax = CSharpTextLanguage.AnalyzeSyntax(snapshot, cancellationToken);
        IEnumerable<ClassifiedSpan> classified = await Classifier.GetClassifiedSpansAsync(
            document,
            new TextSpan(0, snapshot.text.Length),
            cancellationToken
        ).ConfigureAwait(false);
        List<EditorTextSpan> spans = syntax.spans
            .Where(static span => span.style != EditorTextStyle.METHOD && span.style != EditorTextStyle.FIELD)
            .ToList();
        foreach (ClassifiedSpan span in classified)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Style(span.ClassificationType) is { } style)
            {
                spans.Add(new EditorTextSpan(CSharpTextLanguage.ToRange(span.TextSpan), style));
            }
        }
        SemanticModel model = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        EditorTextDiagnostic[] diagnostics = model.GetDiagnostics(cancellationToken: cancellationToken)
            .Where(static diagnostic => diagnostic.Location.IsInSource && diagnostic.Severity >= DiagnosticSeverity.Warning)
            .Select(static diagnostic => new EditorTextDiagnostic(
                CSharpTextLanguage.ToRange(diagnostic.Location.SourceSpan),
                diagnostic.GetMessage(),
                diagnostic.Severity == DiagnosticSeverity.Error
            ))
            .ToArray();
        return new EditorTextAnalysis(spans.OrderBy(static span => span.range.offset).ToArray(), syntax.symbols, diagnostics);
    }

    private async ValueTask<IReadOnlyList<EditorTextCompletion>> CompleteDraftAsync(
        int offset,
        CancellationToken cancellationToken
    ) {
        CompletionService service = CompletionService.GetService(document)!;
        CompletionList? list = await service.GetCompletionsAsync(
            document,
            offset,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        if (list is null)
        {
            return [];
        }
        string prefix = snapshot.text[list.Span.Start..offset];
        SemanticModel model = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        SyntaxNode root = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        MemberAccessExpressionSyntax? access = root.FindToken(Math.Max(0, offset - 1)).Parent
            ?.AncestorsAndSelf()
            .OfType<MemberAccessExpressionSyntax>()
            .FirstOrDefault(member => member.OperatorToken.Span.End <= offset && offset <= member.FullSpan.End);
        INamespaceOrTypeSymbol? container = null;
        if (access is not null)
        {
            container = model.GetSymbolInfo(access.Expression, cancellationToken).Symbol as INamespaceOrTypeSymbol
                        ?? model.GetTypeInfo(access.Expression, cancellationToken).Type;
        }
        ILookup<string, ISymbol> symbols = model.LookupSymbols(offset, container, includeReducedExtensionMethods: true)
            .ToLookup(static symbol => symbol.Name, StringComparer.Ordinal);
        List<EditorTextCompletion> results = [];
        IEnumerable<CompletionItem> matches = list.ItemsList
            .Where(item => item.FilterText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Take(50);
        foreach (CompletionItem item in matches)
        {
            CompletionChange change = await service.GetChangeAsync(document, item, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            CompletionDescription? description = await service.GetDescriptionAsync(document, item, cancellationToken)
                .ConfigureAwait(false);
            ISymbol? symbol = symbols[item.FilterText].FirstOrDefault();
            EditorTextEdit[] edits = (change.TextChanges.IsDefaultOrEmpty ? [change.TextChange] : change.TextChanges)
                .Select(static edit => new EditorTextEdit(CSharpTextLanguage.ToRange(edit.Span), edit.NewText ?? string.Empty))
                .ToArray();
            EditorTextRange range = CSharpTextLanguage.ToRange(list.Span);
            var completion = new EditorTextCompletion(
                item.DisplayText,
                WithDocumentation(description?.Text ?? string.Empty, symbol, cancellationToken),
                range,
                edits.FirstOrDefault(edit => edit.range == range).replacement ?? item.DisplayText
            )
            {
                edits = edits,
                selection = change.NewPosition is int position ? new EditorTextRange(position, 0) : null
            };
            results.Add(completion);
        }
        return results;
    }

    private async ValueTask<string?> ReadHoverAsync(
        int offset,
        CancellationToken cancellationToken
    ) {
        QuickInfoService service = QuickInfoService.GetService(document)!;
        QuickInfoItem? item = await service.GetQuickInfoAsync(document, offset, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            return null;
        }
        string description = string.Join(
            "\n",
            item.Sections.Select(static section => string.Concat(section.TaggedParts.Select(static part => part.Text)))
        );
        SemanticModel model = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        SyntaxNode root = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        SyntaxNode? node = root.FindToken(item.Span.Start).Parent;
        ISymbol? symbol = node is null ? null : model.GetSymbolInfo(node, cancellationToken).Symbol;
        if (symbol is null && node is not null)
        {
            symbol = model.GetDeclaredSymbol(node, cancellationToken);
        }
        return WithDocumentation(description, symbol, cancellationToken);
    }

    private static string WithDocumentation(
        string description,
        ISymbol? symbol,
        CancellationToken cancellationToken
    ) {
        string? xml = symbol?.GetDocumentationCommentXml(cancellationToken: cancellationToken);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return description;
        }
        try
        {
            XElement doc = XElement.Parse(xml);
            foreach (XElement section in doc.Elements())
            {
                string? prefix = section.Name.LocalName switch
                {
                    "summary" => string.Empty,
                    "param" => $"{(string?)section.Attribute("name")}: ",
                    "returns" => "Returns: ",
                    _ => null
                };
                if (prefix is null)
                {
                    continue;
                }
                string[] words = string.Concat(section.Nodes().Select(DocumentationText))
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                string text = string.Join(" ", words);
                if (text.Length != 0 && !description.Contains(text, StringComparison.Ordinal))
                {
                    description = string.IsNullOrEmpty(description) ? prefix + text : description + "\n" + prefix + text;
                }
            }
            return description;
        }
        catch (System.Xml.XmlException)
        {
            return description;
        }
    }

    private static string DocumentationText(XNode node)
        => node switch
    {
        XText text => text.Value,
        XElement element => (string?)element.Attribute("langword")
                            ?? (string?)element.Attribute("name")
                            ?? ((string?)element.Attribute("cref"))?.Split(':').Last()
                            ?? string.Concat(element.Nodes().Select(DocumentationText)),
        _ => string.Empty
    };

    private static EditorTextStyle? Style(string classification)
        => classification switch
    {
        ClassificationTypeNames.ClassName or ClassificationTypeNames.RecordClassName or ClassificationTypeNames.StructName
        or ClassificationTypeNames.RecordStructName or ClassificationTypeNames.EnumName or ClassificationTypeNames.InterfaceName
        or ClassificationTypeNames.DelegateName or ClassificationTypeNames.TypeParameterName => EditorTextStyle.TYPE,
        ClassificationTypeNames.MethodName or ClassificationTypeNames.ExtensionMethodName => EditorTextStyle.METHOD,
        ClassificationTypeNames.FieldName or ClassificationTypeNames.ConstantName or ClassificationTypeNames.PropertyName
        or ClassificationTypeNames.EventName or ClassificationTypeNames.EnumMemberName => EditorTextStyle.FIELD,
        ClassificationTypeNames.ParameterName => EditorTextStyle.PARAMETER,
        ClassificationTypeNames.LocalName => EditorTextStyle.LOCAL,
        _ => null
    };
}
