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
        using InnoEditor.Authoring;

        public sealed class CommandTextLanguage : IAuthoringLanguage
        {
            private const string COMMAND = "print";
            private const string DOCUMENTATION = "print\nWrites the remaining text to the output.";

            public AuthoringLanguage language => new("example.commands", "Command Text", true, true);

            public AuthoringAnalysis Analyze(AuthoringText document)
            {
                string text = document.text;
                List<AuthoringTextSpan> spans = [];
                List<AuthoringTextDiagnostic> diagnostics = [];
                foreach (Match match in Regex.Matches(text, @"^[ \t]*(\w+)", RegexOptions.Multiline))
                {
                    Group token = match.Groups[1];
                    if (token.Value == COMMAND)
                    {
                        spans.Add(new AuthoringTextSpan(
                            token.Index, token.Length, ["example.commands.command", "example.commands.directive", "keyword"]
                        ));
                    }
                    else
                    {
                        diagnostics.Add(new AuthoringTextDiagnostic(token.Index, token.Length, $"Unknown command '{token.Value}'.", true));
                    }
                }
                string? hover = spans.Any(span => document.offset >= span.offset && document.offset < span.offset + span.length)
                                ? DOCUMENTATION
                                : null;
                return new AuthoringAnalysis(
                    [new AuthoringSymbol(COMMAND, DOCUMENTATION)],
                    spans.ToArray(),
                    diagnostics.ToArray(),
                    document.offset is int offset ? Complete(text, offset) : [],
                    hover
                );
            }

            private AuthoringCompletion[] Complete(string text, int offset)
            {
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
                if ((line > 0 && text[line - 1] != '\n') || !COMMAND.StartsWith(text[start..offset], StringComparison.Ordinal))
                {
                    return [];
                }
                return [new AuthoringCompletion(start, offset - start, COMMAND, DOCUMENTATION, COMMAND)];
            }
        }
        """;

    private readonly EditorTextLanguages m_editorTextLanguages = new();

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ScriptLanguageRegistersIndependentCapabilities(
        bool synchronous,
        bool semantic
    ) {
        string flags = synchronous.ToString().ToLowerInvariant() + ", " + semantic.ToString().ToLowerInvariant();
        string example = EXAMPLE.Replace("true, true", flags, StringComparison.Ordinal);
        m_fixture.Write("Editor/CommandTextLanguage.editor.cs", example);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult compilation = m_fixture.CompilePending(reload);
        Assert.True(compilation.success, FormatDiagnostics(compilation));
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime(reloads);
        if (!synchronous && !semantic)
        {
            System.IO.InvalidDataException failure = Assert.Throws<System.IO.InvalidDataException>(() => reload.ApplyPendingReload());
            Assert.Contains("requires synchronous or semantic analysis", failure.Message);
            Assert.Null(reload.authoring.manifest);
            runtime.Start();
            Assert.Null(m_editorTextLanguages.Find(runtime.interactions, "example.commands"));
            return;
        }
        Assert.True(reload.ApplyPendingReload());
        runtime.Start();

        ExerciseLanguage(runtime.interactions, synchronous, semantic);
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
        System.IO.InvalidDataException failure = Assert.Throws<System.IO.InvalidDataException>(() => reload.ApplyPendingReload());
        Assert.Null(reload.authoring.manifest);
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime(reloads);
        runtime.Start();
        Assert.Contains("Multiple Editor extensions declared language 'example.commands'.", failure.Message);
        Assert.Null(m_editorTextLanguages.Find(runtime.interactions, "example.commands"));
    }

    private void ExerciseLanguage(
        IEditorInteractionHost interactions,
        bool synchronous,
        bool semantic
    ) {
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
        IEditorTextLanguageProvider provider = Assert.IsAssignableFrom<IEditorTextLanguageProvider>(
            m_editorTextLanguages.Find(interactions, requested.languageID, out string? displayName)
        );
        Assert.False(provider is EditorModule);
        Assert.Equal("Command Text", displayName);
        Assert.Null(m_editorTextLanguages.Find(interactions, "unknown.language"));
        Assert.Equal(synchronous, provider is IEditorTextLanguage);
        Assert.Equal(semantic, provider is IEditorTextSemanticLanguage);
        var immediate = new EditorTextAnalysisCache();
        Assert.True(immediate.Update(interactions, requested));
        Assert.False(immediate.Update(interactions, requested));
        if (synchronous)
        {
            Assert.NotNull(immediate.analysis);
            Assert.Single(immediate.analysis.spans);
        }
        else
        {
            Assert.Null(immediate.analysis);
        }
        if (provider is not IEditorTextSemanticLanguage semanticProvider)
        {
            return;
        }

        long inputRevision = provider.inputRevision;
        Task<IEditorTextSemanticRevision?> pending = semanticProvider.OpenAsync(requested, CancellationToken.None);
        EditorTextSnapshot current = requested with { revision = Guid.NewGuid(), text = "print hello\nprint" };
        IEditorTextSemanticRevision revision = Assert.IsAssignableFrom<IEditorTextSemanticRevision>(pending.GetAwaiter().GetResult());
        EditorTextAnalysis result = revision.AnalyzeAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(m_editorTextLanguages.IsCurrent(interactions, requested, requested, provider, inputRevision));
        Assert.False(m_editorTextLanguages.IsCurrent(interactions, current, requested, provider, inputRevision));
        Assert.False(m_editorTextLanguages.IsCurrent(interactions, requested, requested, provider, inputRevision + 1));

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
