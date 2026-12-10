using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class TextLanguageExtensionTests : ScriptingPipelineFixture
{
    private const string EXAMPLE = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text.RegularExpressions;
        using System.Threading;
        using System.Threading.Tasks;
        using InnoEditor.Core;
        using InnoEditor.Interactions;

        [EditorTextLanguage("example.commands", "Command Text")]
        public sealed class CommandTextLanguage : IEditorTextSemanticLanguage
        {
            private const string COMMAND = "print";
            private const string DOCUMENTATION = "print\nWrites the remaining text to the output.";
            private static readonly EditorTextStyle COMMAND_STYLE = new(
                "example.commands.command",
                new EditorTextStyle("example.commands.directive", EditorTextStyle.KEYWORD)
            );

            public EditorTextAnalysis Analyze(
                EditorTextSnapshot snapshot,
                CancellationToken cancellationToken
            ) => ReadCommands(snapshot.text, cancellationToken);

            public Task<IEditorTextSemanticRevision?> OpenAsync(
                EditorTextSnapshot snapshot,
                CancellationToken cancellationToken
            ) {
                string text = snapshot.text;
                return Task.Run<IEditorTextSemanticRevision?>(
                    () => new Revision(text, ReadCommands(text, cancellationToken)),
                    cancellationToken
                );
            }

            private static EditorTextAnalysis ReadCommands(
                string text,
                CancellationToken cancellationToken
            ) {
                List<EditorTextSpan> spans = [];
                List<EditorTextDiagnostic> diagnostics = [];
                foreach (Match match in Regex.Matches(text, @"^[ \t]*(\w+)", RegexOptions.Multiline))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Group token = match.Groups[1];
                    var range = new EditorTextRange(token.Index, token.Length);
                    if (token.Value == COMMAND)
                    {
                        spans.Add(new EditorTextSpan(range, COMMAND_STYLE));
                    }
                    else
                    {
                        diagnostics.Add(new EditorTextDiagnostic(range, $"Unknown command '{token.Value}'.", true));
                    }
                }
                return new EditorTextAnalysis(spans.ToArray(), [new EditorTextSymbol(COMMAND, DOCUMENTATION)], diagnostics.ToArray());
            }

            private sealed class Revision(
                string text,
                EditorTextAnalysis analysis
            ) : IEditorTextSemanticRevision
            {
                public Task<EditorTextAnalysis> AnalyzeAsync(CancellationToken cancellationToken)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Task.FromResult(analysis);
                }

                public Task<IReadOnlyList<EditorTextCompletion>> CompleteAsync(
                    int offset,
                    CancellationToken cancellationToken
                ) {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (offset < 0 || offset > text.Length)
                    {
                        return Task.FromResult<IReadOnlyList<EditorTextCompletion>>([]);
                    }
                    int start = offset;
                    while (start > 0 && char.IsLetter(text[start - 1]))
                    {
                        start--;
                    }
                    int line = start;
                    while (line > 0 && text[line - 1] is ' ' or '\t')
                    {
                        line--;
                    }
                    if ((line > 0 && text[line - 1] != '\n')
                        || !COMMAND.StartsWith(text[start..offset], StringComparison.Ordinal))
                    {
                        return Task.FromResult<IReadOnlyList<EditorTextCompletion>>([]);
                    }
                    var range = new EditorTextRange(start, offset - start);
                    return Task.FromResult<IReadOnlyList<EditorTextCompletion>>([
                        new EditorTextCompletion(COMMAND, DOCUMENTATION, range, COMMAND)
                    ]);
                }

                public Task<string?> HoverAsync(
                    int offset,
                    CancellationToken cancellationToken
                ) {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Task.FromResult(analysis.spans.Any(
                        span => offset >= span.range.offset && offset < span.range.offset + span.range.length
                    ) ? DOCUMENTATION : null);
                }
            }
        }
        """;

    [Fact]
    public void ScriptLanguageSuppliesCustomStylesAndRejectsResultsFromAnOldDraft()
    {
        m_fixture.Write("Editor/CommandTextLanguage.editor.cs", EXAMPLE);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult compilation = m_fixture.CompilePending(reload);
        Assert.True(compilation.success, FormatDiagnostics(compilation));
        Assert.True(reload.ApplyPendingReload());
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime(reloads);
        runtime.Start();

        ExerciseLanguage(runtime.interactions);
    }

    [Fact]
    public void DuplicateLanguageIdentifiersPreventGenerationActivation()
    {
        m_fixture.Write("Editor/CommandTextLanguage.editor.cs", EXAMPLE);
        m_fixture.Write(
            "Editor/OtherCommandTextLanguage.editor.cs",
            EXAMPLE.Replace("CommandTextLanguage", "OtherCommandTextLanguage", StringComparison.Ordinal)
        );
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult compilation = m_fixture.CompilePending(reload);
        Assert.True(compilation.success, FormatDiagnostics(compilation));
        Assert.True(reload.ApplyPendingReload());
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime(reloads);

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(runtime.Start);
        Assert.Contains("Multiple Editor extensions declared language 'example.commands'.", failure.Message);
        Assert.Null(EditorTextLanguages.Find(runtime.interactions, "example.commands"));
    }

    private static void ExerciseLanguage(IEditorInteractionHost interactions)
    {
        var requested = new EditorTextSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "example.commands",
            "Commands.txt",
            "print hello\npr",
            false,
            true,
            string.Empty
        );
        IEditorTextSemanticLanguage provider = Assert.IsAssignableFrom<IEditorTextSemanticLanguage>(
            EditorTextLanguages.Find(interactions, requested.languageID, out string? displayName)
        );
        Assert.False(provider is EditorModule);
        Assert.Equal("Command Text", displayName);
        Assert.Null(EditorTextLanguages.Find(interactions, "unknown.language"));

        long inputRevision = provider.inputRevision;
        Task<IEditorTextSemanticRevision?> pending = provider.OpenAsync(requested, CancellationToken.None);
        EditorTextSnapshot current = requested with { revision = Guid.NewGuid(), text = "print hello\nprint" };
        IEditorTextSemanticRevision revision = Assert.IsAssignableFrom<IEditorTextSemanticRevision>(pending.GetAwaiter().GetResult());
        EditorTextAnalysis result = revision.AnalyzeAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(EditorTextLanguages.IsCurrent(interactions, requested, requested, provider, inputRevision));
        Assert.False(EditorTextLanguages.IsCurrent(interactions, current, requested, provider, inputRevision));
        Assert.False(EditorTextLanguages.IsCurrent(interactions, requested, requested, provider, inputRevision + 1));

        EditorTextStyle style = Assert.Single(result.spans).style;
        Assert.Equal("example.commands.command", style.ResolveKey(static _ => true));
        Assert.Equal("example.commands.directive", style.ResolveKey(static key => key != "example.commands.command"));
        Assert.Equal("keyword", style.ResolveKey(static key => key == "keyword"));
        Assert.Null(style.ResolveKey(static _ => false));
        Assert.Equal("Unknown command 'pr'.", Assert.Single(result.diagnostics).message);
        EditorTextCompletion completion = Assert.Single(
            revision.CompleteAsync(requested.text.Length, CancellationToken.None).GetAwaiter().GetResult()
        );
        Assert.Equal("print", completion.replacement);
        Assert.Equal(new EditorTextRange(12, 2), completion.range);
        Assert.Equal(completion.description, revision.HoverAsync(1, CancellationToken.None).GetAwaiter().GetResult());
        Assert.Null(revision.HoverAsync(7, CancellationToken.None).GetAwaiter().GetResult());
    }
}
