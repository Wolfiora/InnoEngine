using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptCompilationRequestTests : ScriptingPipelineFixture
{
    private readonly EditorTextLanguages m_editorTextLanguages = new();

    [Fact]
    public void CodeEditorAnalyzesUnsavedCSharpWithoutCompilingTheProject()
    {
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        var snapshot = new EditorTextSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "inno.csharp",
            "Draft.cs",
            "class Example {\n/// <summary>Example</summary>\nint count = 1;\nstring label = \"draft\";\nint Evaluate() => ;\n}",
            false,
            true,
            string.Empty
        );
        EditorTextAnalysis analysis = Assert.IsType<EditorTextAnalysis>(
            m_editorTextLanguages.Analyze(runtime.interactions, snapshot)
        );
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.KEYWORD && span.range.offset == 0);
        Assert.Contains(analysis.spans, span => span.style == EditorTextStyle.NUMBER && snapshot.text[span.range.offset] == '1');
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.STRING);
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.DOCUMENTATION);
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.FIELD);
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.METHOD);
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.DELIMITER);
        Assert.Contains(analysis.symbols, static symbol => symbol.name == "Evaluate");
        Assert.Contains(analysis.diagnostics, static diagnostic => diagnostic.isError && diagnostic.range.offset > 0);
    }

    [Fact]
    public void CodeEditorUsesGeneratedReferencesAndDocumentationForTheUnsavedDraft()
    {
        m_fixture.Write("Companion.cs", "internal sealed class Companion { public int Value => 1; }");
        m_fixture.Write("Draft.cs", "internal sealed class Draft {}");
        m_fixture.Rescan();
        m_fixture.compiler.GenerateProjectFiles();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        const string SOURCE = """
            using InnoEngine.Animation;
            internal sealed class Draft
            {
                private Companion field = new();
                /// <summary>Counts the item.</summary>
                /// <param name="item">The supplied item.</param>
                /// <returns>The current count.</returns>
                private int Count(int item) => item;
                public int Run(AnimationPlaybackHandle handle)
                {
                    int local = field.Value;
                    Animation.Pause(handle);
                    return Count(local) + Undeclared;
                }
            }
            """;
        var snapshot = new EditorTextSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "inno.csharp",
            AssetPath.Project("Draft.cs").ToString(),
            SOURCE,
            false,
            true,
            string.Empty
        );
        IEditorTextSemanticLanguage language = Assert.IsAssignableFrom<IEditorTextSemanticLanguage>(
            m_editorTextLanguages.Find(runtime.interactions, snapshot.languageID)
        );
        IEditorTextSemanticRevision revision = Assert.IsAssignableFrom<IEditorTextSemanticRevision>(
            CompleteOnOwner(language.OpenAsync(snapshot, default))
        );
        EditorTextAnalysis analysis = CompleteOnOwner(revision.AnalyzeAsync(default));
        Assert.Contains(
            analysis.spans,
            span => span.style == EditorTextStyle.TYPE && span.range.offset == SOURCE.IndexOf("Companion")
        );
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.PARAMETER);
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.LOCAL);
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.FIELD);
        Assert.Contains(analysis.spans, static span => span.style == EditorTextStyle.METHOD);
        Assert.Contains(analysis.diagnostics, static diagnostic => diagnostic.message.Contains("Undeclared", StringComparison.Ordinal));
        Assert.DoesNotContain(
            analysis.diagnostics,
            static diagnostic => diagnostic.message.Contains("Companion", StringComparison.Ordinal)
        );
        int member = SOURCE.IndexOf("Pause(handle)", StringComparison.Ordinal);
        string? hover = CompleteOnOwner(revision.HoverAsync(member, default));
        Assert.Contains("Pauses one live playback.", hover);
        Assert.Contains("Playback handle to pause.", hover);
        Assert.Contains("true when the state changed.", hover);
        string? localHover = CompleteOnOwner(revision.HoverAsync(SOURCE.IndexOf("Count(local)", StringComparison.Ordinal), default));
        Assert.Contains("Counts the item.", localHover);
        Assert.Contains("The supplied item.", localHover);
        Assert.Contains("The current count.", localHover);
        IReadOnlyList<EditorTextCompletion> items = CompleteOnOwner(revision.CompleteAsync(member + 2, default));
        EditorTextCompletion pause = Assert.Single(items, static item => item.label == "Pause");
        Assert.Contains("Pauses one live playback.", pause.description);
        Assert.Contains("Playback handle to pause.", pause.description);
        Assert.Contains("true when the state changed.", pause.description);
    }

    [Fact]
    public void UnimportedTypeCompletionSuppliesOneReplacementAndAnImport()
    {
        m_fixture.Write("Draft.cs", "internal sealed class Draft {}");
        m_fixture.Rescan();
        m_fixture.compiler.GenerateProjectFiles();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        const string SOURCE = "internal sealed class Draft { private AnimationPlayb field; }";
        var snapshot = new EditorTextSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "inno.csharp",
            AssetPath.Project("Draft.cs").ToString(),
            SOURCE,
            false,
            true,
            string.Empty
        );
        IEditorTextSemanticLanguage language = Assert.IsAssignableFrom<IEditorTextSemanticLanguage>(
            m_editorTextLanguages.Find(runtime.interactions, snapshot.languageID)
        );
        IEditorTextSemanticRevision revision = Assert.IsAssignableFrom<IEditorTextSemanticRevision>(
            CompleteOnOwner(language.OpenAsync(snapshot, default))
        );
        int start = SOURCE.IndexOf("AnimationPlayb", StringComparison.Ordinal);
        IReadOnlyList<EditorTextCompletion> items = CompleteOnOwner(revision.CompleteAsync(start + "AnimationPlayb".Length, default));
        EditorTextCompletion item = Assert.Single(items, static item => item.label == "AnimationPlaybackHandle");
        Assert.Equal(new EditorTextRange(start, "AnimationPlayb".Length), item.range);
        Assert.Contains(item.edits, static edit => edit.replacement.Contains("using InnoEngine.Animation;", StringComparison.Ordinal));
        string completed = SOURCE;
        foreach (EditorTextEdit edit in item.edits.OrderByDescending(static edit => edit.range.offset))
        {
            completed = completed.Remove(edit.range.offset, edit.range.length).Insert(edit.range.offset, edit.replacement);
        }
        Assert.Contains("private AnimationPlaybackHandle field;", completed);
    }

    [Fact]
    public void RuntimeScriptProjectionSupportsMessageOnlyLogging()
    {
        m_fixture.Write(
            "LogProbe.cs",
            """
            using InnoEngine.Logging;
            internal static class LogProbe
            {
                public static void Run() => Log.Info("test");
            }
            """
        );
        m_fixture.Rescan();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(autoCompile: false);
        reload.Start();
        ScriptCompilationResult result = m_fixture.CompilePending(reload);
        Assert.True(result.success, string.Join(Environment.NewLine, result.diagnostics));
    }

    [Fact]
    public void AutomaticPublicationDoesNotQueueItselfButExternalMountChangesStillDo()
    {
        m_fixture.WriteVersionedBehavior(1);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(autoCompile: true);
        reload.Start();
        Assert.True(m_fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        Assert.False(
            reload.isCompilationPending,
            "Publishing this script generation must not queue another generation from its own catalog notification."
        );
        CompleteUnloadVerification(reload);
        m_fixture.assets.ReplaceSourceMounts(m_fixture.assets.sourceMounts);
        Assert.True(reload.isCompilationPending, "An external source-mount publication must still invalidate scripting inputs.");
    }

    [Theory]
    [InlineData("panel.md", "panel.TXT", true, true)]
    [InlineData("panel.md", "panel.TXT", false, false)]
    public void PresentationSourceRenamesQueueReloadOnlyForTheConfiguredCompiler(
        string source,
        string target,
        bool configureCompiler,
        bool expectedPending
    ) {
        using var fixture = new ScriptingFixture(
            presentationCompiler: configureCompiler ? new TextPresentationCompiler() : null
        );
        fixture.WriteVersionedBehavior(1);
        fixture.Write(source, "Presentation source");
        using ScriptReloadHost reload = fixture.CreateReloadHost(autoCompile: true);
        reload.Start();
        Assert.True(fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        Assert.False(reload.isCompilationPending);

        fixture.assets.Move(AssetPath.Project(source), AssetPath.Project(target));

        Assert.Equal(expectedPending, reload.isCompilationPending);
    }

    [Fact]
    [Trait("ProcessIsolation", "Required")]
    public void EditorAutomaticallyReplacesAnExitedAuthoringProcessOnlyOncePerDeployment()
    {
        WriteVersion(m_fixture, 1);
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready,
            () => scripting.progress.status,
            timeoutMilliseconds: 60_000,
            progress: () => scripting.progress.fraction
        );
        ScriptAuthoringSession session = GetAuthoring(runtime);
        using Process original = Process.GetProcessById(Assert.IsType<int>(session.processID));
        original.Kill();
        Assert.True(original.WaitForExit(10_000));
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => session.processID is int id && id != original.Id && scripting.state == EditorScriptCompilationState.Ready,
            () => scripting.progress.status
        );
        using Process replacement = Process.GetProcessById(Assert.IsType<int>(session.processID));
        replacement.Kill();
        Assert.True(replacement.WaitForExit(10_000));
        PumpEditorUntil(m_fixture, runtime, () => session.manifest is null, () => scripting.progress.status);
        Assert.True(SpinWait.SpinUntil(() => session.retirement.IsCompletedSuccessfully, TimeSpan.FromSeconds(12)));
        runtime.Update(new EditorFrame());
        Assert.Equal(0, session.workerCount);
        Assert.Equal(EditorScriptCompilationState.Failed, scripting.state);
        Assert.Contains(
            m_fixture.host.diagnostics.Capture().SelectMany(report => report.diagnostics),
            item => item.code == "INNO-EXT-UPDATE"
        );
        IScriptCompilationTicket ticket = scripting.RequestCompilation();
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready && ticket.isCompleted,
            () => scripting.progress.status
        );
        Assert.Equal(ScriptCompilationTicketState.Succeeded, ticket.state);
        Assert.NotNull(session.processID);
        Assert.DoesNotContain(
            m_fixture.host.diagnostics.Capture().SelectMany(report => report.diagnostics),
            item => item.code == "INNO-EXT-UPDATE"
        );
    }

    [Fact]
    public void EditorAutomaticCompilationClosesModalAndTicketCompletesAtPublication()
    {
        WriteVersion(m_fixture, 1);
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        PumpEditorUntil(m_fixture, runtime, () => scripting.state == EditorScriptCompilationState.Ready, () => scripting.progress.status);
        AssertCompilationModalHidden(runtime);
        ScriptCompilationResult initial = Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
        for (int frame = 0; frame < 150; frame++)
        {
            runtime.Update(new EditorFrame(1f / 60f, frame / 60f, true));
            Assert.Equal(EditorScriptCompilationState.Ready, scripting.state);
            Assert.Same(initial, scripting.lastCompilation);
            Thread.Sleep(5);
        }

        ScriptAuthoringSession session = GetAuthoring(runtime);
        int original = Assert.IsType<int>(session.processID);
        Assert.Equal(1, ReadLatestVersion(m_fixture, runtime));
        WriteVersion(m_fixture, 2);
        m_fixture.Rescan();
        IScriptCompilationTicket ticket = scripting.RequestCompilation();
        EditorModalExtension modal = runtime.modals.Single(value => value.id == "scripting.compilation");
        Assert.Equal("Compiling Scripts", modal.title);
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => modal.TryGetProgress(out EditorModalProgress progress) && progress.title == "Applying Scripts",
            () => scripting.progress.status,
            focused: false
        );
        Assert.True(scripting.progress.isApplying);
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready && ticket.isCompleted,
            () => scripting.progress.status,
            focused: false
        );
        Assert.Equal(ScriptCompilationTicketState.Succeeded, ticket.state);
        AssertCompilationModalHidden(runtime);
        Assert.NotEqual(original, session.processID);
        Assert.Equal(2, ReadLatestVersion(m_fixture, runtime));
        Task retirement = session.retirement;
        Assert.True(SpinWait.SpinUntil(() => retirement.IsCompletedSuccessfully, TimeSpan.FromSeconds(10)));
        Assert.Equal(1, session.workerCount);
    }

    [Fact]
    public void AutomaticSavePublishesWhileTheEditorRemainsUnfocused()
    {
        using var fixture = new ScriptingFixture(enableFileSystemWatcher: true, fileWatcherFlushDelayMs: 0);
        WriteVersion(fixture, 1);
        fixture.Rescan();
        using EditorInteractionRuntime runtime = fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        PumpEditorUntil(fixture, runtime, () => scripting.state == EditorScriptCompilationState.Ready, () => scripting.progress.status);
        ScriptCompilationResult initial = Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
        WriteVersion(fixture, 2);
        PumpEditorUntil(
            fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready && !ReferenceEquals(initial, scripting.lastCompilation),
            () => scripting.progress.status,
            focused: false
        );
        Assert.Null(scripting.currentTicket);
        Assert.Equal(2, ReadLatestVersion(fixture, runtime));
    }

    [Fact]
    public void UnfocusedEditorReconcilesRenameReplacementAndDeletion()
    {
        using var fixture = new ScriptingFixture(enableFileSystemWatcher: true, fileWatcherFlushDelayMs: 0);
        WriteVersion(fixture, 1);
        fixture.Write("Keep.cs", "public sealed class Keep {}");
        fixture.Rescan();
        using EditorInteractionRuntime runtime = fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        PumpEditorUntil(fixture, runtime, () => scripting.state == EditorScriptCompilationState.Ready, () => scripting.progress.status);
        ScriptCompilationResult? previous = scripting.lastCompilation;
        fixture.Move("VersionedBehavior.cs", "Moved.cs");
        WaitForPublication();
        Assert.Equal(1, ReadLatestVersion(fixture, runtime));

        string moved = Path.Combine(fixture.projectRoot, "Assets", "Moved.cs");
        string replacement = Path.Combine(fixture.projectRoot, "replacement.tmp");
        File.WriteAllText(replacement, File.ReadAllText(moved).Replace("= 1;", "= 2;", StringComparison.Ordinal));
        File.Move(replacement, moved, overwrite: true);
        WaitForPublication();
        Assert.Equal(2, ReadLatestVersion(fixture, runtime));

        File.Delete(moved);
        WaitForPublication();
        Assert.DoesNotContain(GetAuthoring(runtime).manifest!.types, type => type.name == "VersionedBehavior");

        void WaitForPublication()
        {
            PumpEditorUntil(
                fixture,
                runtime,
                () => scripting.state == EditorScriptCompilationState.Ready && !ReferenceEquals(previous, scripting.lastCompilation),
                () => scripting.progress.status,
                focused: false
            );
            previous = scripting.lastCompilation;
        }
    }

    [Fact]
    public void EditorQueuesLatestAutomaticChangeWithoutReplacingAcceptedTicketWhileReloadIsBlocked()
    {
        using var fixture = new ScriptingFixture(enableFileSystemWatcher: true, fileWatcherFlushDelayMs: 0);
        WriteVersion(fixture, 1);
        fixture.Rescan();
        var reloads = new EditorReloadCoordinator();
        using EditorInteractionRuntime runtime = fixture.CreateEditorRuntime(reloads);
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        PumpEditorUntil(
            fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready,
            () => $"{scripting.state}: {scripting.progress.status}; ticket={scripting.currentTicket?.state}",
            timeoutMilliseconds: 120_000
        );
        ScriptCompilationResult initial = Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
        IScriptCompilationTicket? accepted = scripting.currentTicket;
        var guard = new DeferredReloadGuard();
        using IDisposable registration = reloads.RegisterGuard(guard);
        using (fixture.host.generations.AcquireRead("fixture active Play session"))
        {
            Assert.Equal(ScriptCompilationTicketState.Failed, scripting.RequestCompilation().state);
            Assert.Same(accepted, scripting.currentTicket);
            WriteVersion(fixture, 2);
            fixture.Rescan();
            WriteVersion(fixture, 3);
            fixture.Rescan();
            for (int frame = 0; frame < 30; frame++)
            {
                fixture.assets.Update();
                using (fixture.editorSession.EnterExecutionScope())
                {
                    runtime.Update(new EditorFrame(1f / 60f, frame / 60f, true));
                }
                Thread.Sleep(5);
            }

            Assert.Same(initial, scripting.lastCompilation);
            Assert.Same(accepted, scripting.currentTicket);
            Assert.Contains("fixture active Play", scripting.progress.status);
            AssertCompilationModalHidden(runtime);
        }

        guard.isBlocked = false;
        using (fixture.editorSession.EnterExecutionScope())
        {
            runtime.Update(new EditorFrame(1f / 60f, 0.5f, false));
        }
        Assert.Equal(EditorScriptCompilationState.Compiling, scripting.state);
        Assert.Same(accepted, scripting.currentTicket);

        PumpEditorUntil(
            fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready && !ReferenceEquals(initial, scripting.lastCompilation),
            () => $"{scripting.state}: {scripting.progress.status}; ticket={scripting.currentTicket?.state}",
            focused: false,
            timeoutMilliseconds: 120_000
        );
        Assert.Equal(GenerationState.Ready, fixture.host.generations.state);
        Assert.Equal(3, ReadLatestVersion(fixture, runtime));
    }

    [Fact]
    public void HiddenEditorReconcilesSaveBurstsBeforePublishingManualCompilation()
    {
        using var fixture = new ScriptingFixture(enableFileSystemWatcher: true, fileWatcherFlushDelayMs: 0);
        WriteVersion(fixture, 1);
        fixture.Rescan();
        using EditorInteractionRuntime runtime = fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        PumpEditorUntil(fixture, runtime, () => scripting.state == EditorScriptCompilationState.Ready, () => scripting.progress.status);
        IScriptCompilationTicket ticket = scripting.RequestCompilation();
        runtime.Update(new EditorFrame(1f / 60f, 0, true));
        Assert.Equal(ScriptCompilationTicketState.Compiling, ticket.state);
        for (int version = 2; version <= 5; version++)
        {
            WriteVersion(fixture, version);
            runtime.Update(new EditorFrame(1f / 60f, version / 60f, false));
        }
        PumpEditorUntil(fixture, runtime, () => ticket.isCompleted, () => scripting.progress.status, focused: false);
        Assert.Equal(ScriptCompilationTicketState.Succeeded, ticket.state);
        Assert.Equal(5, ReadLatestVersion(fixture, runtime));
    }

    [Fact]
    public void NewCompilationTicketSupersedesTheExactPreviousRequest()
    {
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        _ = runtime.panelCount;
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        IScriptCompilationTicket first = scripting.RequestCompilation();
        IScriptCompilationTicket second = scripting.RequestCompilation();
        Assert.Equal(ScriptCompilationTicketState.Superseded, first.state);
        Assert.True(first.isCompleted);
        Assert.True(second.requestID > first.requestID);
        Assert.Same(second, scripting.currentTicket);
        Assert.Equal(ScriptCompilationTicketState.Queued, second.state);
    }

    [Fact]
    [Trait("ProcessIsolation", "Required")]
    public void SupersededCompilationCannotPublishIntoTheNextProgressOperation()
    {
        m_fixture.Write("Progress.cs", "public sealed class ProgressPayload { }");
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        reload.ReloadScripting();
        ScriptReloadProgress first = reload.progress;
        Assert.True(reload.TryCompilePending(out Task<ScriptCompilationResult>? running));
        reload.ReloadScripting();
        ScriptReloadProgress queued = reload.progress;
        Assert.True(queued.operationID > first.operationID);
        Assert.False(reload.CancelCompilation(first.operationID));
        _ = CompleteCompilationOnOwner(running!);
        Assert.Null(reload.lastCompilation);
        Assert.Same(queued, reload.progress);
        Assert.Equal(0f, queued.fraction);
        Assert.Contains("queued", queued.stage);
        Assert.False(queued.canCancel);
        Assert.True(reload.TryCompilePending(out Task<ScriptCompilationResult>? replacement));
        Assert.True(CompleteCompilationOnOwner(replacement!).success);
        ScriptReloadProgress compiled = reload.progress;
        Assert.Equal(queued.operationID, compiled.operationID);
        Assert.Equal(0.8f, compiled.fraction);
        Assert.Contains("waiting for generation activation", compiled.stage);
        Assert.False(compiled.canCancel);
        Assert.Equal(0f, queued.fraction);
    }

    [Fact]
    [Trait("ProcessIsolation", "Required")]
    public void CompilationFailureDoesNotPublishSuccessfulWorkflowCompletion()
    {
        m_fixture.Write("InvalidProgress.cs", "public sealed class Broken {");
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult result = m_fixture.CompilePending(reload);
        Assert.False(result.success);
        Assert.Contains("failed", reload.progress.stage);
        Assert.False(reload.progress.canCancel);
        Assert.False(reload.progress.cancellationRequested);
    }

    [Fact]
    [Trait("ProcessIsolation", "Required")]
    public void CompilationRequestPreservesAnUnpublishedManualReload()
    {
        WriteVersion(m_fixture, 1);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        Assert.True(m_fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        using Process previous = Process.GetProcessById(Assert.IsType<int>(reload.authoring.processID));

        Assert.True(m_fixture.CompilePending(reload).success);
        reload.RequestCompilation();
        Assert.True(reload.TryCompilePending(out Task<ScriptCompilationResult>? current));
        ScriptCompilationResult result = CompleteCompilationOnOwner(current!);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.Empty(result.compiledAssemblyNames);
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.True(previous.HasExited);
        Assert.NotEqual(previous.Id, reload.authoring.processID);
    }

    [Fact]
    public void CompilationRequestKeepsTheUnchangedGenerationAndArtifacts()
    {
        WriteVersion(m_fixture, 1);
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready && scripting.lastCompilation is not null,
            () => scripting.progress.status
        );
        ScriptCompilationResult initial = Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
        Assert.True(initial.success, FormatDiagnostics(initial));
        Assert.Equal(1, ReadLatestVersion(m_fixture, runtime));
        long activeTypeVersion = GetAuthoring(runtime).manifest!.revision;

        IScriptCompilationTicket ticket = scripting.RequestCompilation();
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => ticket.isCompleted && scripting.state == EditorScriptCompilationState.Ready,
            () => scripting.progress.status
        );
        ScriptCompilationResult reused = Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
        Assert.True(reused.success, FormatDiagnostics(reused));
        Assert.Empty(reused.compiledAssemblyNames);
        Assert.Equal(initial.outputDirectory, reused.outputDirectory);
        Assert.Equal(ScriptCompilationTicketState.Succeeded, ticket.state);
        Assert.NotSame(initial, reused);
        Assert.Equal(activeTypeVersion, GetAuthoring(runtime).manifest!.revision);
    }

    [Fact]
    [Trait("ProcessIsolation", "Required")]
    public void ReloadScriptsReplacesTheProcessAndReusesArtifacts()
    {
        WriteVersion(m_fixture, 1);
        WritePluginPackage(
            m_fixture.projectRoot,
            "counter.iplugin",
            m_fixture.host.serialization,
            new PluginManifest { pluginId = "tests.counter", displayName = "Counter" },
            new Dictionary<string, byte[]>
            {
                ["Assets/PluginCounter.editor.cs"] = Encoding.UTF8.GetBytes("""
                    using InnoEditor.Authoring;

                    public sealed class PluginCounter : IAuthoringTextQuery
                    {
                        private static int value;
                        public AuthoringTextQuery query => new("test.plugin-next", "Increments the plugin counter.");
                        public string Capture() => (++value).ToString();
                    }
                    """),
                ["Assets/PluginCounter.editor.cs.imeta"] = CreateScriptSourceMeta(m_fixture.host.serialization, Guid.NewGuid())
            }
        );
        m_fixture.Write("Counter.editor.cs", """
            using InnoEditor.Authoring;
            using InnoEditor.Interactions;

            [EditorModule("test.counter")]
            public sealed class Counter : EditorModule
            {
                private static event System.Action? increment;
                private static int value;

                protected override void OnStart(EditorContext context) => increment += Increment;

                private void Increment() => value++;

                internal static string Next()
                {
                    increment?.Invoke();
                    return value.ToString();
                }
            }

            public sealed class CounterQuery : IAuthoringTextQuery
            {
                public AuthoringTextQuery query => new("test.next", "Increments the module counter.");
                public string Capture() => Counter.Next();
            }
            """);
        m_fixture.Rescan();
        Assert.True(m_fixture.RefreshPlugins());
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(
            runtime.context.modules.Get<ScriptingCompilationProbe>().compilation
        );
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready && scripting.lastCompilation is not null,
            () => scripting.progress.status,
            timeoutMilliseconds: 60_000,
            progress: () => scripting.progress.fraction
        );
        ScriptCompilationResult initial = Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
        Assert.True(initial.success, FormatDiagnostics(initial));
        Assert.Equal(1, ReadLatestVersion(m_fixture, runtime));
        ScriptAuthoringSession session = GetAuthoring(runtime);
        IEditorActions actions = runtime.interactions;
        IEditorQueries queries = runtime.interactions;
        EditorMenuModel menu = runtime.interactions.For("editor/main-menu").BuildMenu();
        EditorMenuItem tools = Assert.Single(menu.items, item => item.label == "Tools");
        EditorMenuItem scripts = Assert.Single(tools.children, item => item.label == "Scripting");
        Assert.Equal(["Reload Scripts", "Reload Plugins"], scripts.children.Select(item => item.label));
        Assert.Equal("1", Next("test.next"));
        Assert.Equal("1", Next("test.plugin-next"));
        for (int cycle = 0; cycle < 2; cycle++)
        {
            Assert.Equal("2", Next("test.next"));
            Assert.Equal("2", Next("test.plugin-next"));
            using Process previous = Process.GetProcessById(Assert.IsType<int>(session.processID));
            long revision = session.manifest!.revision;
            EditorActionDescriptor action = Assert.Single(actions.Describe("scripting/reload"));
            EditorActionResult submitted = actions.Execute(new EditorActionRequest(action.action));
            Assert.True(submitted.succeeded, submitted.message);
            Assert.Equal("Queued", submitted.values["state"]);
            PumpEditorUntil(
                m_fixture,
                runtime,
                () => scripting.state == EditorScriptCompilationState.Ready && !ReferenceEquals(initial, scripting.lastCompilation),
                () => scripting.progress.status
            );
            IScriptCompilationTicket ticket = Assert.IsAssignableFrom<IScriptCompilationTicket>(scripting.currentTicket);
            Assert.Equal(submitted.values["requestID"], ticket.requestID.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(ScriptCompilationTicketState.Succeeded, ticket.state);
            ScriptCompilationResult reused = Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
            Assert.True(reused.success, FormatDiagnostics(reused));
            Assert.Empty(reused.compiledAssemblyNames);
            Assert.Equal(initial.outputDirectory, reused.outputDirectory);
            Assert.True(previous.HasExited);
            Assert.NotEqual(previous.Id, session.processID);
            Assert.Equal(1, session.workerCount);
            Assert.True(session.manifest!.revision > revision);
            Assert.Equal("1", Next("test.next"));
            Assert.Equal("1", Next("test.plugin-next"));
            initial = reused;
        }

        object? Next(string id)
            => ReadQuery(queries, new EditorQueryRequest(Assert.Single(queries.DescribeQueries(id)).query));
    }

    [Fact]
    [Trait("Acceptance", "Lifecycle")]
    [Trait("ProcessIsolation", "Required")]
    public void NeutralSnapshotSurvivesRetirementWithoutKeepingTheScriptGenerationAlive()
    {
        m_fixture.Write("SnapshotPayload.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class SnapshotPayload : GameBehavior
            {
                [SerializableProperty] public int count = 42;
            }
            """);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        AuthoringType type = Assert.Single(reload.authoring.manifest!.types, value => value.name == "SnapshotPayload");
        Assert.DoesNotContain(m_fixture.host.types.current.types, item => item.stableID == type.id);
        using Process previous = Process.GetProcessById(Assert.IsType<int>(reload.authoring.processID));
        var types = new Dictionary<string, Type> { ["count"] = typeof(int) };
        Assert.Equal(42, m_fixture.host.serialization.ReadDetachedProperties(type.defaults, types)["count"]);
        SerializationSnapshot snapshot = m_fixture.host.serialization.CaptureSnapshot(new CapturedScriptPayload(type.defaults));
        byte[] original = snapshot.ToArray();

        m_fixture.Write("SnapshotPayload.cs", "public sealed class ReplacementPayload { }");
        ScriptCompilationResult replacement = m_fixture.CompilePending(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.True(previous.HasExited);
        Assert.NotEqual(previous.Id, reload.authoring.processID);
        Assert.DoesNotContain(reload.authoring.manifest!.types, value => value.id == type.id);
        Assert.Equal(original, snapshot.ToArray());
        Assert.NotEmpty(original);
        GC.KeepAlive(snapshot);
    }

    [Fact]
    [Trait("Acceptance", "Lifecycle")]
    [Trait("ProcessIsolation", "Required")]
    public void ActionMenuReloadRetiresTheReplacedTypeAndKeepsLastGoodAfterFailure()
    {
        m_fixture.WriteVersionedBehavior(1);
        WriteAction(1);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime(reloads);
        runtime.Start();
        EditorMenuModel retainedMenu = runtime.interactions.For("tests/menu-lifecycle").BuildMenu();
        Assert.Equal("Generation 1", Assert.Single(retainedMenu.items).label);
        IEditorActions actions = runtime.interactions;
        EditorActionDescriptor retainedDescriptor = Assert.Single(actions.Describe("tests.lifecycle.action"));
        EditorActionDescriptor retainedParameters = Assert.Single(actions.Describe("tests.lifecycle.parameters"));
        EditorActionValueContract parameterRoot = Assert.Single(
            retainedParameters.parameterContracts.Where(value => value.contract == retainedParameters.argumentContract)
        );
        Assert.Equal("label", Assert.Single(parameterRoot.members).name);
        IEditorQueries queries = runtime.interactions;
        EditorQueryDescriptor retainedQuery = Assert.Single(queries.DescribeQueries("tests.lifecycle.query"));
        Assert.Equal("Runs the generation 1 lifecycle action.", retainedDescriptor.description);
        Assert.Equal(string.Empty, retainedParameters.description);
        Assert.Equal("Reads the generation 1 label.", retainedQuery.description);
        Assert.Equal("Generation 1", ReadQuery(queries, new EditorQueryRequest(retainedQuery.query)));
        var request = new EditorActionRequest(
            retainedDescriptor.action,
            area: retainedDescriptor.area,
            expectedGeneration: retainedDescriptor.generation
        );
        Assert.True(actions.Execute(request).succeeded);
        AssertMenu(runtime, 1);
        Assert.Throws<InvalidOperationException>(() => m_fixture.ResolveActiveType("ReloadedAction"));
        int workerID = Assert.IsType<int>(reload.authoring.processID);
        using Process previous = Process.GetProcessById(workerID);
        using EditorActionClient client = actions.CreateClient();
        Guid pendingEdit = client.BeginEdit("Plugin generation edit").operationID;
        Assert.True(client.Update(pendingEdit, request).succeeded);

        m_fixture.Write("Editor/LifecycleAction.editor.cs", "public sealed class ReloadedAction {");
        ScriptCompilationResult failed = m_fixture.CompilePending(reload);
        Assert.False(failed.success);
        Assert.False(reload.ApplyPendingReload());
        AssertMenu(runtime, 1, enabled: false);
        Assert.True(client.Update(pendingEdit, request).succeeded);
        Assert.Equal("Generation 1", ReadQuery(queries, new EditorQueryRequest(retainedQuery.query)));

        WriteAction(2);
        ScriptCompilationResult replacement = m_fixture.CompilePending(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.True(previous.HasExited);
        Assert.NotEqual(previous.Id, reload.authoring.processID);
        Assert.Equal(EditorActionStatus.TargetUnavailable, client.GetOperation(pendingEdit).status);
        AssertMenu(runtime, 2);
        Assert.Equal(EditorActionStatus.Conflict, actions.Execute(request).status);
        EditorActionDescriptor currentDescriptor = Assert.Single(actions.Describe("tests.lifecycle.action"));
        Assert.NotEqual(retainedDescriptor.generation, currentDescriptor.generation);
        Assert.True(actions.Execute(new EditorActionRequest(currentDescriptor.action, area: currentDescriptor.area)).succeeded);
        EditorQueryDescriptor currentQuery = Assert.Single(queries.DescribeQueries("tests.lifecycle.query"));
        Assert.NotEqual(retainedQuery.generation, currentQuery.generation);
        Assert.Equal("Runs the generation 2 lifecycle action.", currentDescriptor.description);
        Assert.Equal("Reads the generation 2 label.", currentQuery.description);
        Assert.Equal("Generation 2", ReadQuery(queries, new EditorQueryRequest(currentQuery.query)));
        AssertMenu(runtime, 2);
        var stale = new EditorQueryRequest(retainedQuery.query, expectedGeneration: retainedQuery.generation);
        Assert.Equal(EditorActionStatus.Conflict, queries.CaptureQuery(stale).status);

        Assert.Equal("Generation 1", Assert.Single(retainedMenu.items).label);
        GC.KeepAlive(retainedMenu);
        GC.KeepAlive(retainedDescriptor);
        Assert.Equal("label", Assert.Single(parameterRoot.members).name);
        GC.KeepAlive(retainedParameters);

        void WriteAction(int version)
            => m_fixture.Write("Editor/LifecycleAction.editor.cs", $$"""
                using InnoEditor.Authoring;

                public sealed class ReloadedParameterAction : IAuthoringAction
                {
                    public AuthoringAction action => new("tests.lifecycle.parameters", "Parameters", acceptsLabel: true);

                    public string Execute(AuthoringActionInput input) => input.label is null ? "Missing label." : "";
                }

                public sealed class ReloadedAction : IAuthoringAction
                {
                    public AuthoringAction action => new(
                        "tests.lifecycle.action",
                        "Generation {{version}}",
                        "Runs the generation {{version}} lifecycle action.",
                        "tests/menu-lifecycle",
                        "Generation",
                        transactional: true
                    );

                    public string Execute(AuthoringActionInput input)
                        => !input.historyFaulted && input.selectionCount == 0 ? "" : "The current contract is unavailable.";
                }

                public sealed class ReloadedQuery : IAuthoringTextQuery
                {
                    public AuthoringTextQuery query => new("tests.lifecycle.query", "Reads the generation {{version}} label.");

                    public string Capture() => "Generation {{version}}";
                }
                """);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ScriptAuthoringSession GetAuthoring(EditorInteractionRuntime runtime)
    {
        Assert.True(runtime.interactions.TryGetModule(out IEditorAuthoring? extension));
        return extension!.authoring;
    }

    private static void WriteVersion(
        ScriptingFixture fixture,
        int version
    ) => fixture.Write("VersionedBehavior.cs", $$"""
        using InnoEngine.Scene;
        using InnoEngine.Serialization;

        public sealed class VersionedBehavior : GameBehavior
        {
            [SerializableProperty]
            public int version { get; set; } = {{version}};
        }
        """);

    private static int ReadLatestVersion(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime
    ) {
        AuthoringType behavior = Assert.Single(GetAuthoring(runtime).manifest!.types, type => type.name == "VersionedBehavior");
        Assert.DoesNotContain(fixture.host.types.current.types, type => type.stableID == behavior.id);
        var types = new Dictionary<string, Type> { ["version"] = typeof(int) };
        return Assert.IsType<int>(fixture.host.serialization.ReadDetachedProperties(behavior.defaults, types)["version"]);
    }

    private static void AssertCompilationModalHidden(EditorInteractionRuntime runtime)
    {
        EditorModalExtension modal = runtime.modals.Single(value => value.id == "scripting.compilation");
        Assert.True(modal.TryGetPresentation(out EditorModalExtension.Presentation presentation));
        Assert.False(presentation.isVisible);
        Assert.False(modal.TryGetProgress(out _));
    }

    // Reload and fixture retirement must remain on their creating owner thread.
    private static ScriptCompilationResult CompleteCompilationOnOwner(Task<ScriptCompilationResult> compilation)
        => compilation.GetAwaiter().GetResult();

    private static T CompleteOnOwner<T>(Task<T> work) => work.GetAwaiter().GetResult();

    private static void AssertMenu(
        EditorInteractionRuntime runtime,
        int version,
        bool enabled = true
    ) {
        EditorMenuItem item = Assert.Single(runtime.interactions.For("tests/menu-lifecycle").BuildMenu().items);
        Assert.Equal("Generation " + version, item.label);
        Assert.Equal("tests.lifecycle.action", item.actionID);
        Assert.Equal(enabled, item.availability.canExecute);
    }

    private sealed class TextPresentationCompiler : IScriptPresentationCompiler
    {
        public string fingerprint => "test-text";
        public IReadOnlyList<string> referencePaths => [];
        public IReadOnlyList<string> sourceExtensions => [".txt"];

        public ValueTask<ScriptPresentationResource?> PrepareAsync(
            string stagingDirectory,
            IReadOnlyDictionary<string, string> sources,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public ValueTask CompleteAsync(
            string assemblyPath,
            IReadOnlyList<string> referencePaths,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }

    private sealed class DeferredReloadGuard : IEditorReloadGuard
    {
        public bool canRequestReload => !isBlocked;
        public bool canActivateReload => !isBlocked;
        public string? blockingReason => isBlocked ? "Waiting for fixture active Play to retire." : null;

        internal bool isBlocked { get; set; } = true;
    }
}
