using System;
using System.Collections.Generic;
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
            EditorTextLanguages.Analyze(runtime.interactions, snapshot)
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
            EditorTextLanguages.Find(runtime.interactions, snapshot.languageID)
        );
        IEditorTextSemanticRevision revision = Assert.IsAssignableFrom<IEditorTextSemanticRevision>(
            CompleteOnOwner(language.OpenAsync(snapshot, default))
        );
        EditorTextAnalysis analysis = CompleteOnOwner(revision.AnalyzeAsync(default));
        Assert.Contains(analysis.spans, span => span.style == EditorTextStyle.TYPE && span.range.offset == SOURCE.IndexOf("Companion"));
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
            EditorTextLanguages.Find(runtime.interactions, snapshot.languageID)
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
    [InlineData("panel.TXT", "panel.md", true, true)]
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
    public void EditorAutomaticCompilationClosesModalAndTicketCompletesAtPublication()
    {
        WriteVersion(m_fixture, 1);
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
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
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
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
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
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
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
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
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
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
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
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
        reload.RecompileScripting();
        ScriptReloadProgress first = reload.progress;
        Assert.True(reload.TryCompilePending(out Task<ScriptCompilationResult>? running));
        reload.RecompileScripting();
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
    public void UnchangedScriptingActionKeepsTheActiveGenerationAndArtifacts()
    {
        WriteVersion(m_fixture, 1);
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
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

        IEditorActions actions = runtime.interactions;
        EditorActionDescriptor action = Assert.Single(actions.Describe("scripting/reload"));
        Assert.True(actions.Execute(new EditorActionRequest(action.action, area: action.area)).succeeded);
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => scripting.state == EditorScriptCompilationState.Ready && !ReferenceEquals(initial, scripting.lastCompilation),
            () => scripting.progress.status
        );
        ScriptCompilationResult reused = Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
        Assert.True(reused.success, FormatDiagnostics(reused));
        Assert.Empty(reused.compiledAssemblyNames);
        Assert.Equal(initial.outputDirectory, reused.outputDirectory);
        Assert.Equal(activeTypeVersion, GetAuthoring(runtime).manifest!.revision);
    }

    [Fact]
    [Trait("Acceptance", "Lifecycle")]
    [Trait("ProcessIsolation", "Required")]
    public void NeutralSnapshotSurvivesRetirementWithoutKeepingTheScriptGenerationAlive()
    {
        m_fixture.Write("SnapshotPayload.cs", """
            using InnoEngine.Serialization;
            public sealed class SnapshotPayload : ISerializable
            {
                [SerializableProperty] public int count = 42;
            }
            """);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        (SerializationSnapshot snapshot, WeakReference retired) = CaptureScriptSnapshot(m_fixture);
        byte[] original = snapshot.ToArray();

        m_fixture.Write("SnapshotPayload.cs", "public sealed class ReplacementPayload { }");
        ScriptCompilationResult replacement = m_fixture.CompilePending(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.False(retired.IsAlive, "The neutral snapshot retained the old script type across retirement.");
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
        Assert.Equal("Generation 1", queries.CaptureQuery(new EditorQueryRequest(retainedQuery.query)).value);
        var request = new EditorActionRequest(
            retainedDescriptor.action,
            area: retainedDescriptor.area,
            expectedGeneration: retainedDescriptor.generation
        );
        Assert.True(actions.Execute(request).succeeded);
        WeakReference previous = CaptureActiveActionType(m_fixture, runtime, 1);
        using EditorActionClient client = actions.CreateClient();
        Guid pendingEdit = client.BeginEdit("Plugin generation edit").operationID;
        Assert.True(client.Update(pendingEdit, request).succeeded);

        m_fixture.Write("Editor/LifecycleAction.editor.cs", "public sealed class ReloadedAction {");
        ScriptCompilationResult failed = m_fixture.CompilePending(reload);
        Assert.False(failed.success);
        Assert.False(reload.ApplyPendingReload());
        AssertMenu(runtime, 1, enabled: false);
        Assert.True(client.Update(pendingEdit, request).succeeded);
        Assert.Equal("Generation 1", queries.CaptureQuery(new EditorQueryRequest(retainedQuery.query)).value);

        WriteAction(2);
        ScriptCompilationResult replacement = m_fixture.CompilePending(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.False(previous.IsAlive, "The retired Action type survived the public generation barrier.");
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
        Assert.Equal("Generation 2", queries.CaptureQuery(new EditorQueryRequest(currentQuery.query)).value);
        _ = CaptureActiveActionType(m_fixture, runtime, 2);

        Assert.Equal("Generation 1", Assert.Single(retainedMenu.items).label);
        GC.KeepAlive(retainedMenu);
        GC.KeepAlive(retainedDescriptor);
        Assert.Equal("label", Assert.Single(parameterRoot.members).name);
        GC.KeepAlive(retainedParameters);

        void WriteAction(int version)
            => m_fixture.Write("Editor/LifecycleAction.editor.cs", $$"""
                using InnoEditor.Interactions;
                using InnoEngine.Serialization;

                public sealed class ReloadedParameters : ISerializable
                {
                    [SerializableProperty]
                    public string label { get; set; } = "Generation {{version}}";
                }

                [EditorAction("tests.lifecycle.parameters")]
                public sealed class ReloadedParameterAction : EditorArgumentAction<ReloadedParameters>
                {
                    protected override EditorActionResult Execute(EditorActionArgumentContext<ReloadedParameters> context)
                        => EditorActionResult.Success();
                }

                [EditorAction(
                    "tests.lifecycle.action",
                    "tests/menu-lifecycle",
                    transactional = true,
                    description = "Runs the generation {{version}} lifecycle action."
                )]
                public sealed class ReloadedAction(IEditorActions actions, IEditorQueries queries) : EditorAction
                {
                    protected override EditorActionPresentation Describe(EditorActionContext context)
                        => new(true, false, "Generation {{version}}");
                    protected override EditorActionResult Execute(EditorActionContext context)
                    {
                        EditorActionDescriptor descriptor = actions.Describe("tests.lifecycle.action")[0];
                        var request = new EditorActionRequest(
                            descriptor.action,
                            area: descriptor.area,
                            expectedGeneration: descriptor.generation
                        );
                        EditorHistorySnapshot history = queries.GetHistory();
                        EditorSelectionSnapshot selection = queries.GetSelection();
                        return actions.Query(request).canExecute && !history.isFaulted && selection.references.Count == 0
                            ? EditorActionResult.Success()
                            : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The current contract is unavailable.");
                    }
                }

                [EditorMenu("tests.lifecycle.action", "tests/menu-lifecycle", "Generation")]
                public sealed class ReloadedMenu;

                [EditorQuery("tests.lifecycle.query", description = "Reads the generation {{version}} label.")]
                public sealed class ReloadedQuery : EditorQuery<string>
                {
                    protected override string Capture(EditorQueryContext context) => "Generation {{version}}";
                }
                """);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CaptureActiveActionType(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime,
        int expectedVersion
    ) {
        AssertMenu(runtime, expectedVersion);
        return new WeakReference(fixture.ResolveActiveType("ReloadedAction"));
    }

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
        return Assert.IsType<int>(fixture.host.serialization.ReadScalarProperties(behavior.defaults, types)["version"]);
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (SerializationSnapshot, WeakReference) CaptureScriptSnapshot(ScriptingFixture fixture)
    {
        Type type = fixture.ResolveActiveType("SnapshotPayload");
        ISerializable payload = (ISerializable)Activator.CreateInstance(type)!;
        return (fixture.host.serialization.CaptureSnapshot(new CapturedScriptPayload(payload)), new WeakReference(type));
    }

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
