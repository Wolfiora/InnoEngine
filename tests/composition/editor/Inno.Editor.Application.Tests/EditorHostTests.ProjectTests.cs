using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.ProjectTests;
using Inno.Editor.Scripting;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ProjectTestsAreListedRunAgainstPreviewsAndReported()
    {
        using var routing = new EditorViewportInputs(static _ => null);
        int previewStarts = 0;
        using InteractionFixture host = OpenPreviews(PreviewComposition(_ => previewStarts++, routing));
        GameScene source = host.scenes.LoadNewSceneAdditive();
        source.name = "Unsaved Edit Scene";
        PreviewCounterSystem authored = source.AddSystem<PreviewCounterSystem>();
        int authoredCount = authored.count;
        const string C_FIXTURE = "Inno.Editor.Application.Tests.ProjectTestFixtures.";

        IReadOnlyList<EditorTestSnapshot> listed = Assert.IsAssignableFrom<IReadOnlyList<EditorTestSnapshot>>(
            host.interactions.CaptureQuery(new EditorQueryRequest("test/list")).value
        );
        EditorTestSnapshot play = Assert.Single(listed, test => test.id == C_FIXTURE + "PlayStepsAPreviewCopy");
        Assert.Equal("Play", play.kind);
        Assert.Equal("Editor", Assert.Single(listed, test => test.id == C_FIXTURE + "EditorSeesOpenScenes").kind);

        EditorActionResult passed = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = C_FIXTURE + "PlayStepsAPreviewCopy" })
        );
        Assert.True(passed.succeeded, passed.message);
        Assert.Equal("1", passed.values["passed"]);
        EditorTestResult result = Assert.Single(Results(host));
        Assert.True(result.passed, result.message);
        Assert.Equal(3, result.frames);
        Assert.Equal(authoredCount, authored.count);
        Assert.Empty(
            Assert
                .IsAssignableFrom<IEditorPreviewSessions>(
                    host.interactions.TryGetModule(out IEditorPreviewSessions? previews) ? previews : null
                )
                .Capture()
        );
        Assert.Contains(
            host.interactions.eventJournal.Read(0, ["test"], 10).events,
            entry => entry.name == C_FIXTURE + "PlayStepsAPreviewCopy" && entry.status == "Passed"
        );

        EditorActionResult replaced = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = C_FIXTURE + "PlayReplacesOnlyItsOwnScene" })
        );
        Assert.True(replaced.succeeded, Assert.Single(Results(host)).message);
        Assert.Same(source, host.scenes.activeScene);
        Assert.Same(source, Assert.Single(host.scenes.loadedScenes));
        Assert.False(source.isDestroyed);
        Assert.Equal("Unsaved Edit Scene", source.name);
        Assert.Equal(authoredCount, authored.count);
        Assert.Empty(
            Assert
                .IsAssignableFrom<IEditorPreviewSessions>(
                    host.interactions.TryGetModule(out IEditorPreviewSessions? remaining) ? remaining : null
                )
                .Capture()
        );

        int playPreviews = previewStarts;
        EditorActionResult failed = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = C_FIXTURE + "Editor" })
        );
        Assert.Equal(playPreviews, previewStarts);
        Assert.Equal(EditorActionStatus.Failed, failed.status);
        Assert.Contains("1 of 2 tests failed", failed.message);
        EditorTestResult failure = Assert.Single(Results(host), test => !test.passed);
        Assert.Equal("Expected failure.", failure.message);
        Assert.Contains(nameof(ProjectTestFixtures.EditorReportsAFailure), failure.stackTrace);
        Assert.EndsWith("EditorSeesOpenScenes", Results(host).Single(test => test.passed).id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BorrowedPlayTestPreviewRetiresAfterFailureOrCancellation(bool cancel)
    {
        using InteractionFixture host = OpenPreviews(PreviewComposition());
        GameScene source = host.scenes.LoadNewSceneAdditive();
        source.name = "Edit Scene";
        Assert.True(host.interactions.TryGetModule(out IEditorPlayTestScope? scope));
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        using var cancellation = new CancellationTokenSource();
        var expectedFailure = new InvalidOperationException("Play test failed.");
        IEditorPlayTestWorld? borrowed = null;
        Action run = () => scope!.Run(
            source,
            7,
            world =>
            {
                borrowed = world;
                Assert.NotSame(source, world.scene);
                Assert.Same(world.scene, SceneManager.activeScene);
                world.scene.name = "Isolated Scene";
                if (cancel)
                {
                    cancellation.Cancel();
                    world.Step(1);
                    return;
                }
                throw expectedFailure;
            },
            cancellation.Token
        );

        if (cancel)
        {
            Assert.Equal(cancellation.Token, Assert.Throws<OperationCanceledException>(run).CancellationToken);
        }
        else
        {
            Assert.Same(expectedFailure, Assert.Throws<InvalidOperationException>(run));
        }

        Assert.NotNull(borrowed);
        Assert.Throws<InvalidOperationException>(() => borrowed.scene);
        Assert.Empty(previews!.Capture());
        Assert.Same(source, SceneManager.activeScene);
        Assert.Equal("Edit Scene", source.name);
    }

    [Fact]
    public void ProjectTestRunRejectsFiltersWithoutMatches()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());

        EditorActionResult result = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = "NoMatchingProjectTest" })
        );

        Assert.Equal(EditorActionStatus.Failed, result.status);
        Assert.Contains("No project tests matched filter", result.message);
        Assert.Contains("matched 0; total 0; passed 0; failed 0", result.message);
        Assert.Empty(Results(host));
    }

    [Fact]
    public void ProjectTestRunRejectsWhenNoTestsAreDiscovered()
    {
        using InteractionFixture host = OpenInteractions(
            CreateOptions(catalogRoots: [typeof(EditorProductSession).Assembly, typeof(EditorTestAttribute).Assembly])
        );
        IReadOnlyList<EditorTestSnapshot> discovered = Assert.IsAssignableFrom<IReadOnlyList<EditorTestSnapshot>>(
            host.interactions.CaptureQuery(new EditorQueryRequest("test/list")).value
        );
        Assert.Empty(discovered);

        EditorActionResult result = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun())
        );

        Assert.Equal(EditorActionStatus.Failed, result.status);
        Assert.Contains("No project tests were discovered.", result.message);
        Assert.Contains("Add a public [EditorTest] or [PlayTest] method.", result.message);
        Assert.Contains("Discovered 0; matched 0; total 0; passed 0; failed 0.", result.message);
        Assert.Empty(Results(host));
    }

    [Fact]
    public void StaticProjectTestMethodsRunAndInvalidDeclarationsFail()
    {
        using var routing = new EditorViewportInputs(static _ => null);
        using InteractionFixture host = OpenPreviews(PreviewComposition(routing: routing));
        host.scenes.LoadNewSceneAdditive();
        const string C_FIXTURE = "Inno.Editor.Application.Tests.ProjectTestFixtures.";

        ProjectTestFixtures.staticEditorInvocationCount = 0;
        EditorActionResult editor = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = C_FIXTURE + "StaticPasses" })
        );
        Assert.True(editor.succeeded, editor.message);
        Assert.Equal("1", editor.values["total"]);
        Assert.Equal("1", editor.values["passed"]);
        Assert.Equal("0", editor.values["failed"]);
        Assert.Equal(1, ProjectTestFixtures.staticEditorInvocationCount);
        Assert.True(Assert.Single(Results(host)).passed);

        ProjectTestFixtures.staticPlayInvocationCount = 0;
        EditorActionResult play = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = C_FIXTURE + "StaticPlayRuns" })
        );
        Assert.True(play.succeeded, play.message);
        Assert.Equal(1, ProjectTestFixtures.staticPlayInvocationCount);
        Assert.Equal(1L, Assert.Single(Results(host)).frames);

        ProjectTestFixtures.staticInvalidInvocationCount = 0;
        EditorActionResult invalid = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = C_FIXTURE + "StaticInvalidReturn" })
        );
        Assert.Equal(EditorActionStatus.Failed, invalid.status);
        Assert.Contains("1 of 1 tests failed", invalid.message);
        Assert.Contains("must return void", invalid.message);
        Assert.Equal(0, ProjectTestFixtures.staticInvalidInvocationCount);
        EditorTestResult failed = Assert.Single(Results(host));
        Assert.False(failed.passed);
        Assert.Contains("must return void", failed.message);
    }

    [Fact]
    public void AsyncStateMachineProjectTestMethodsAreRejectedWithoutInvocation()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        const string C_FIXTURE = "Inno.Editor.Application.Tests.ProjectTestFixtures.";
        ProjectTestFixtures.staticAsyncVoidInvocationCount = 0;

        EditorActionResult result = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = C_FIXTURE + "StaticAsyncVoid" })
        );

        Assert.Equal(EditorActionStatus.Failed, result.status);
        Assert.Contains("must be synchronous", result.message);
        Assert.Equal(0, ProjectTestFixtures.staticAsyncVoidInvocationCount);
        EditorTestResult failure = Assert.Single(Results(host));
        Assert.False(failure.passed);
        Assert.Contains("must be synchronous", failure.message);
    }

    [Fact]
    public void RediscoveryQualifiesTestIDsAfterAnOverloadIsAdded()
    {
        string assets = Directory.CreateDirectory(Path.Combine(m_project, "Assets")).FullName;
        string source = Path.Combine(assets, "CatalogProbe.test.cs");
        File.WriteAllText(source, """
            using InnoEditor.PlayMode;
            public static partial class CatalogProbe
            {
                [EditorTest] public static void Check() {}
            }
            """);
        using InteractionFixture host = OpenInteractions(CreateOptions());
        host.interactions.TryGetModule(out IEditorScriptCompilation? scripting);
        Assert.NotNull(scripting);
        const string C_NAME = "CatalogProbe.Check";
        Assert.Equal(C_NAME, Assert.Single(Discover()));

        File.AppendAllText(source, """

            public static partial class CatalogProbe
            {
                [EditorTest] public static void Check(EditorTestContext context) {}
            }
            """);
        host.project.assets.Rescan();
        string[] ids = Discover();
        Assert.Equal(2, ids.Length);
        Assert.DoesNotContain(C_NAME, ids);
        foreach (string id in ids)
        {
            EditorActionResult result = host.interactions.Execute(
                host.interactions.CreateRequest("test/run", new EditorTestRun { filter = id })
            );
            Assert.True(result.succeeded, result.message);
            Assert.Equal(id, Assert.Single(Results(host)).id);
        }

        string[] Discover()
        {
            IScriptCompilationTicket ticket = scripting.RequestCompilation();
            bool completed = SpinWait.SpinUntil(() =>
            {
                host.Update(0.016f);
                return ticket.isCompleted;
            }, TimeSpan.FromMinutes(2));
            Assert.True(completed && ticket.state == ScriptCompilationTicketState.Succeeded, ticket.status);
            IReadOnlyList<EditorTestSnapshot> listed = Assert.IsAssignableFrom<IReadOnlyList<EditorTestSnapshot>>(
                host.interactions.CaptureQuery(new EditorQueryRequest("test/list")).value
            );
            return listed.Select(static test => test.id)
                .Where(static id => id.StartsWith(C_NAME, StringComparison.Ordinal))
                .ToArray();
        }
    }

    [Fact]
    public void OverloadedProjectTestsKeepDistinctListedResultAndEventIdentities()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        const string C_FIXTURE = "Inno.Editor.Application.Tests.ProjectTestFixtures.";
        const string C_OVERLOAD = C_FIXTURE + nameof(ProjectTestFixtures.OverloadedCheck);
        IReadOnlyList<EditorTestSnapshot> listed = Assert.IsAssignableFrom<IReadOnlyList<EditorTestSnapshot>>(
            host.interactions.CaptureQuery(new EditorQueryRequest("test/list")).value
        );
        EditorTestSnapshot[] overloads = listed.Where(test => test.id.StartsWith(C_OVERLOAD, StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, overloads.Length);
        Assert.Contains(listed, test => test.id == C_FIXTURE + nameof(ProjectTestFixtures.StaticPasses));

        foreach ((string parameters, string invocation) in new[]
                 {
                     ("()", "instance"),
                     ("(EditorTestContext)", "static"),
                     ("(Int32)", string.Empty)
                 }
        ) {
            string id = Assert.Single(overloads, test => test.id.StartsWith(C_OVERLOAD + parameters, StringComparison.Ordinal)).id;
            ProjectTestFixtures.overloadedInvocation = string.Empty;
            EditorActionResult reply = host.interactions.Execute(
                host.interactions.CreateRequest("test/run", new EditorTestRun { filter = id.ToUpperInvariant() })
            );
            Assert.Equal(invocation.Length != 0, reply.succeeded);
            Assert.Equal(invocation, ProjectTestFixtures.overloadedInvocation);
            EditorTestResult result = Assert.Single(Results(host));
            Assert.Equal(id, result.id);
            if (!reply.succeeded)
            {
                Assert.Contains("must take no parameters or one EditorTestContext parameter", result.message);
            }

            Assert.Contains(
                host.interactions.eventJournal.Read(0, ["test"], 10).events,
                entry => entry.name == id && entry.status == (reply.succeeded ? "Passed" : "Failed")
            );
        }

        EditorActionResult grouped = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = "OverloadedCheck" })
        );
        Assert.Equal(EditorActionStatus.Failed, grouped.status);
        Assert.Equal(overloads.Select(static test => test.id), Results(host).Select(static result => result.id));
    }

    private static IReadOnlyList<EditorTestResult> Results(InteractionFixture host)
        => Assert.IsAssignableFrom<IReadOnlyList<EditorTestResult>>(
            host.interactions.CaptureQuery(new EditorQueryRequest("test/results")).value
        );
}
