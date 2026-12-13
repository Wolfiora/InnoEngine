using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Input;
using Inno.Editor.Application;
using Inno.Editor.Automation;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.ProjectTests;
using Inno.Editor.Scene;
using Inno.Editor.ScriptExecution;
using Inno.Editor.Scripting;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Reload;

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
        const string FIXTURE = "Inno.Editor.Application.Tests.ProjectTestFixtures.";

        IReadOnlyList<EditorTestSnapshot> listed = Assert.IsAssignableFrom<IReadOnlyList<EditorTestSnapshot>>(
            host.interactions.CaptureQuery(new EditorQueryRequest("test/list")).value
        );
        EditorTestSnapshot play = Assert.Single(listed, test => test.id == FIXTURE + "PlayStepsAPreviewCopy");
        Assert.Equal("Play", play.kind);
        Assert.Equal("Editor", Assert.Single(listed, test => test.id == FIXTURE + "EditorSeesOpenScenes").kind);

        EditorActionResult passed = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = FIXTURE + "PlayStepsAPreviewCopy" })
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
            entry => entry.name == FIXTURE + "PlayStepsAPreviewCopy" && entry.status == "Passed"
        );

        EditorActionResult replaced = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = FIXTURE + "PlayReplacesOnlyItsOwnScene" })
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
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = FIXTURE + "Editor" })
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
        const string FIXTURE = "Inno.Editor.Application.Tests.ProjectTestFixtures.";

        ProjectTestFixtures.staticEditorInvocationCount = 0;
        EditorActionResult editor = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = FIXTURE + "StaticPasses" })
        );
        Assert.True(editor.succeeded, editor.message);
        Assert.Equal("1", editor.values["total"]);
        Assert.Equal("1", editor.values["passed"]);
        Assert.Equal("0", editor.values["failed"]);
        Assert.Equal(1, ProjectTestFixtures.staticEditorInvocationCount);
        Assert.True(Assert.Single(Results(host)).passed);

        ProjectTestFixtures.staticPlayInvocationCount = 0;
        EditorActionResult play = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = FIXTURE + "StaticPlayRuns" })
        );
        Assert.True(play.succeeded, play.message);
        Assert.Equal(1, ProjectTestFixtures.staticPlayInvocationCount);
        Assert.Equal(1L, Assert.Single(Results(host)).frames);

        ProjectTestFixtures.staticInvalidInvocationCount = 0;
        EditorActionResult invalid = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = FIXTURE + "StaticInvalidReturn" })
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
        const string FIXTURE = "Inno.Editor.Application.Tests.ProjectTestFixtures.";
        ProjectTestFixtures.staticAsyncVoidInvocationCount = 0;

        EditorActionResult result = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = FIXTURE + "StaticAsyncVoid" })
        );

        Assert.Equal(EditorActionStatus.Failed, result.status);
        Assert.Contains("must be synchronous", result.message);
        Assert.Equal(0, ProjectTestFixtures.staticAsyncVoidInvocationCount);
        EditorTestResult failure = Assert.Single(Results(host));
        Assert.False(failure.passed);
        Assert.Contains("must be synchronous", failure.message);
    }

    [Fact]
    public void AttachedCliRunsProjectTestEditsAndReopensTheSavedScene()
    {
        string assets = Directory.CreateDirectory(Path.Combine(m_project, "Assets")).FullName;
        File.WriteAllText(Path.Combine(assets, "RenameProbe.test.cs"), """
            using InnoEditor.PlayMode;

            public sealed class RenameProbe
            {
                [EditorTest]
                public void Edit(EditorTestContext context)
                {
                    var target = context.scenes[0].FindObject("GameObject").identity.persistentID;
                    context.Execute(
                        new EditorTestCommand("scene/rename", "\"Intermediate\"", target),
                        new EditorTestCommand("scene/rename", "\"Saved\"", target)
                    );
                }
            }
            """);
        Guid objectID;
        Guid generation;
        using (InteractionFixture host = OpenInteractions(CreateOptions()))
        {
            Assert.True(host.interactions.TryGetModule(out IEditorScriptCompilation? scripting));
            IScriptCompilationTicket ticket = scripting!.RequestCompilation();
            Assert.True(
                SpinWait.SpinUntil(() =>
                {
                    host.Update(0.016f);
                    return ticket.isCompleted;
                }, TimeSpan.FromMinutes(2))
            );
            Assert.True(ticket.state == ScriptCompilationTicketState.Succeeded, ticket.status);
            host.Update(0.016f);
            IEditorActions actions = host.interactions;
            EditorActionResult scene = actions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
            EditorActionResult child = actions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, scene.objects));
            objectID = Assert.Single(child.objects).persistentID;
            string discovery = Path.Combine(m_project, "TestEndpoints");
            var cli = new EditorCliApplication();
            var server = new EditorAutomationServer(new EditorAutomationServerOptions
            {
                projectDirectory = m_project,
                discoveryDirectory = discovery
            }, host.interactions);
            try
            {
                JsonElement listed = Send(new { operation = "query", query = "test/list" });
                generation = listed.EnumerateArray()
                    .Single(item => item.GetProperty("id").GetString() == "RenameProbe.Edit")
                    .GetProperty("generation")
                    .GetGuid();
                JsonElement run = Send(new
                {
                    operation = "execute",
                    action = "test/run",
                    arguments = new { filter = "RenameProbe.Edit", expectedGeneration = generation }
                });
                Assert.Equal("1", run.GetProperty("values").GetProperty("passed").GetString());
                Assert.Equal("Saved", host.identities.Get<GameObject>(objectID)!.name);
                Send(new { operation = "execute", action = "editor/undo" });
                Assert.Equal("GameObject", host.identities.Get<GameObject>(objectID)!.name);
                Send(new { operation = "execute", action = "editor/redo" });
                Send(new { operation = "execute", action = "editor/save" });
            }
            finally
            {
                List<Exception> failures = [];
                RetireCaptureTransport(server, failures);
                Assert.Empty(failures);
            }

            JsonElement Send(object request)
            {
                using var input = new StringReader(JsonSerializer.Serialize(request) + Environment.NewLine);
                using var output = new StringWriter();
                using var errors = new StringWriter();
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                Task<int> call = cli.RunAsync(
                    ["attach", "--session", server.session.sessionID.ToString("D"), "--discovery", discovery, "--stdio"],
                    input,
                    output,
                    errors,
                    budget.Token
                );
                Assert.True(
                    SpinWait.SpinUntil(() =>
                    {
                        server.Pump();
                        return call.IsCompleted;
                    }, TimeSpan.FromSeconds(50))
                );
                Assert.True(call.GetAwaiter().GetResult() == 0, errors.ToString() + output);
                return JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data");
            }
        }

        using InteractionFixture reopened = OpenInteractions(CreateOptions());
        Assert.True(reopened.interactions.TryGetModule(out SceneQueries? queries));
        SceneAssetSnapshot asset = Assert.Single(queries!.GetAssets(), item => item.openTarget.HasValue);
        var load = new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [asset.openTarget!.Value]);
        Assert.True(reopened.interactions.Execute(load).succeeded);
        Assert.Equal("Saved", reopened.identities.Get<GameObject>(objectID)!.name);
        EditorActionRequest stale = reopened.interactions.CreateRequest(
            "test/run",
            new EditorTestRun { filter = "RenameProbe.Edit", expectedGeneration = generation }
        );
        Assert.Equal(EditorActionStatus.Conflict, reopened.interactions.Execute(stale).status);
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
        const string NAME = "CatalogProbe.Check";
        Guid generation = Guid.Empty;
        Assert.Equal(NAME, Assert.Single(Discover()));
        Guid firstGeneration = generation;

        File.AppendAllText(source, """

            public static partial class CatalogProbe
            {
                [EditorTest] public static void Check(EditorTestContext context) {}
            }
            """);
        host.project.assets.Rescan();
        string[] ids = Discover();
        Assert.Equal(2, ids.Length);
        Assert.DoesNotContain(NAME, ids);
        Assert.NotEqual(Guid.Empty, firstGeneration);
        Assert.NotEqual(firstGeneration, generation);
        EditorActionResult stale = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = NAME, expectedGeneration = firstGeneration })
        );
        Assert.Equal(EditorActionStatus.Conflict, stale.status);
        Assert.Empty(Results(host));
        foreach (string id in ids)
        {
            EditorActionResult result = host.interactions.Execute(
                host.interactions.CreateRequest("test/run", new EditorTestRun { filter = id, expectedGeneration = generation })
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
            host.Update(0.016f);
            IReadOnlyList<EditorTestSnapshot> listed = Assert.IsAssignableFrom<IReadOnlyList<EditorTestSnapshot>>(
                host.interactions.CaptureQuery(new EditorQueryRequest("test/list")).value
            );
            generation = listed.First(test => test.id.StartsWith(NAME, StringComparison.Ordinal)).generation;
            return listed.Select(static test => test.id)
                .Where(static id => id.StartsWith(NAME, StringComparison.Ordinal))
                .ToArray();
        }
    }

    [Fact]
    public void ProjectTestsSeeFixturesWhileNormalPlayAndPlayTestFramesSeeRuntimeAssets()
    {
        string assets = Directory.CreateDirectory(Path.Combine(m_project, "Assets")).FullName;
        File.WriteAllText(Path.Combine(assets, "Content.txt"), "runtime");
        File.WriteAllText(Path.Combine(assets, "Content.editor.txt"), "authoring");
        File.WriteAllText(Path.Combine(assets, "Content.tests.txt"), "fixture");
        File.WriteAllText(Path.Combine(assets, "EditorScopePanel.editor.cs"), """
            using InnoEditor.Authoring;

            public sealed class EditorScopePanel : IAuthoringPanel
            {
                public AuthoringPanel panel => new("scope.editor-panel", "Editor Panel", false, ["Editor content."]);
            }
            """);
        File.WriteAllText(Path.Combine(assets, "AssetScopeBehavior.cs"), """
            using System;
            using InnoEngine.Assets;
            using InnoEngine.Reflection;
            using InnoEngine.Scene;

            [StableTypeID("6927d340-3534-4eb0-8ecd-2f1077e59276")]
            public sealed class AssetScopeBehavior : GameBehavior
            {
                protected override void Update()
                {
                    if (!Assets.TryLoad<TextAsset>(new AssetPath("Content.txt").WithCallerSource(), out _)
                        || Assets.TryLoad<TextAsset>(new AssetPath("Content.editor.txt").WithCallerSource(), out _)
                        || Assets.TryLoad<TextAsset>(new AssetPath("Content.tests.txt").WithCallerSource(), out _))
                    {
                        throw new InvalidOperationException("Game behavior must see only Runtime assets.");
                    }
                    gameObject.name = "Runtime assets verified";
                }
            }
            """);
        File.WriteAllText(Path.Combine(assets, "AssetScopeProbe.tests.cs"), """
            using InnoEditor.Authoring;
            using InnoEditor.PlayMode;
            using InnoEngine.Assets;

            public sealed class TestsPanel : IAuthoringPanel
            {
                public AuthoringPanel panel => new("scope.tests-panel", "Tests Panel", false, ["Tests-only content."]);
            }

            public sealed class AssetScopeProbe
            {
                [EditorTest]
                public void EditorChecksScope(EditorTestContext context)
                {
                    CheckAssets(context.assert);
                    var scene = context.scenes[0];
                    var owner = scene.FindObject("GameObject");
                    var query = new EditorTestCommand("scene/objects", target: scene.identity.persistentID);
                    var initial = context.Query(query);
                    context.Execute(
                        new EditorTestCommand("scene/rename", "\"First\"", owner.identity.persistentID),
                        new EditorTestCommand("scene/rename", "\"Second\"", owner.identity.persistentID)
                    );
                    context.assert.True(context.Query(query).Contains("Second"));
                    context.Execute(new EditorTestCommand("editor/undo"));
                    context.assert.Equal(initial, context.Query(query));
                }

                [PlayTest]
                public void PlayChecksScope(PlayTestContext context)
                {
                    CheckAssets(context.assert);
                    context.Step();
                    context.assert.True(context.scene.FindObject("Runtime assets verified") is not null);
                    CheckAssets(context.assert);
                }

                private void CheckAssets(TestAssert assert)
                {
                    assert.True(Assets.TryLoad<TextAsset>(new AssetPath("Content.txt").WithCallerSource(), out _));
                    assert.True(Assets.TryLoad<TextAsset>(new AssetPath("Content.editor.txt").WithCallerSource(), out _));
                    assert.True(Assets.TryLoad<TextAsset>(new AssetPath("Content.tests.txt").WithCallerSource(), out _));
                }
            }
            """);

        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        EditorPlayModeLoop play = null!;
        using InteractionFixture host = OpenInteractions(
            ProjectTestOptions(),
            (
                product,
                resources
            ) =>
            {
                var execution = new EditorPlayExecutionOptions
                {
                    createSession = () => new ScriptExecutionSession(product.project, product.execution!),
                    createInput = gameInput.CreateBackend,
                    encodeInput = new EditorExecutionInput().Encode,
                    releaseOutput = static () => {}
                };
                play = new EditorPlayModeLoop { execution = execution };
                var previews = new EditorPreviewOptions
                {
                    execution = execution,
                    createSubsystems = PreviewComposition().createSubsystems
                };
                return [previews, routing, .. PlayServices(product, resources, gameInput, play)];
            }
        );
        Assert.True(host.interactions.TryGetModule(out IEditorScriptCompilation? scripting));
        IScriptCompilationTicket ticket = scripting!.RequestCompilation();
        bool completed = SpinWait.SpinUntil(() =>
        {
            host.Update(0.016f);
            return ticket.isCompleted;
        }, TimeSpan.FromMinutes(2));
        Assert.True(completed && ticket.state == ScriptCompilationTicketState.Succeeded, ticket.status);
        host.Update(0.016f);
        Assert.Contains(host.interactions.GetPanels(), panel => panel.id == "scope.editor-panel");

        GameScene scene = host.scenes.LoadNewSceneAdditive();
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameObject owner = edits!.CreateGameObject(scene);
        var type = new TypeRef(new Guid("6927d340-3534-4eb0-8ecd-2f1077e59276"));
        EditorActionResult added = host.interactions.Execute(
            host.interactions.CreateRequest(
                SceneActionIDs.ADD_COMPONENT,
                type,
                new[] { new EditorObjectReference(owner) }
            )
        );
        Assert.True(added.succeeded, added.message);

        EditorActionResult result = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = "AssetScopeProbe." })
        );
        Assert.True(result.succeeded, result.message + string.Join(Environment.NewLine, Results(host).Select(test => test.message)));
        Assert.Equal("2", result.values["passed"]);
        Assert.Equal(1L, Assert.Single(Results(host), test => test.id == "AssetScopeProbe.PlayChecksScope").frames);

        EditorActionResult entered = host.interactions.Execute(new EditorActionRequest("play-mode/enter"));
        Assert.True(entered.succeeded, entered.message);
        EditorPlayModeSnapshot playing = PumpPlayMode(host, play, EditorPlayModeState.Playing);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/pause")).succeeded);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/step")).succeeded);
        EditorPlayModeSnapshot afterFrame = QueryPlayMode(host);
        Assert.True(afterFrame.state == EditorPlayModeState.Playing, afterFrame.failure);
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        SceneObjectSnapshot runtimeObject = Assert.Single(queries!.GetObjects(Assert.Single(playing.scenes)));
        Assert.Equal("Runtime assets verified", runtimeObject.name);
        Assert.Equal(owner.identity.persistentID, runtimeObject.reference.persistentID);
        Assert.NotEqual(runtimeObject.name, owner.name);
        Assert.DoesNotContain(host.interactions.GetPanels(), panel => panel.id == "scope.tests-panel");

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Editing);
    }

    [Fact]
    public void OverloadedProjectTestsKeepDistinctListedResultAndEventIdentities()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        const string FIXTURE = "Inno.Editor.Application.Tests.ProjectTestFixtures.";
        const string OVERLOAD = FIXTURE + nameof(ProjectTestFixtures.OverloadedCheck);
        IReadOnlyList<EditorTestSnapshot> listed = Assert.IsAssignableFrom<IReadOnlyList<EditorTestSnapshot>>(
            host.interactions.CaptureQuery(new EditorQueryRequest("test/list")).value
        );
        EditorTestSnapshot[] overloads = listed.Where(test => test.id.StartsWith(OVERLOAD, StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, overloads.Length);
        Assert.Contains(listed, test => test.id == FIXTURE + nameof(ProjectTestFixtures.StaticPasses));

        foreach ((string parameters, string invocation) in new[]
                 {
                     ("()", "instance"),
                     ("(EditorTestContext)", "static"),
                     ("(Int32)", string.Empty)
                 }
        ) {
            string id = Assert.Single(overloads, test => test.id.StartsWith(OVERLOAD + parameters, StringComparison.Ordinal)).id;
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

    private EditorHostOptions ProjectTestOptions()
    {
        EditorHostOptions defaults = CreateOptions();
        var worker = new ProjectWorkerHost();
        return new EditorHostOptions
        {
            projectDirectory = defaults.projectDirectory,
            dotnetHost = defaults.dotnetHost,
            keyboard = defaults.keyboard,
            createEngineHost = defaults.createEngineHost,
            executionWorker = worker.CreateLaunch(defaults.dotnetHost),
            composeServices = defaults.composeServices
        };
    }

    private static IReadOnlyList<EditorTestResult> Results(InteractionFixture host)
        => Assert.IsAssignableFrom<IReadOnlyList<EditorTestResult>>(
            host.interactions.CaptureQuery(new EditorQueryRequest("test/results")).value
        );
}
