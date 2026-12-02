using System.Collections.Generic;
using System.Linq;
using Xunit;
using Inno.Adapter.Input;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.ProjectTests;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ProjectTestsAreListedRunAgainstPreviewsAndReported()
    {
        using var routing = new EditorViewportInputs(static _ => null);
        using var gameInput = new EventInputSource(0);
        using EditorHost host = OpenTestHost(
            CreateOptions(
                previews: PreviewComposition(routing: routing),
                playMode: PlayModeComposition(gameInput, routing)
            )
        );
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

        EditorActionResult failed = host.interactions.Execute(
            host.interactions.CreateRequest("test/run", new EditorTestRun { filter = C_FIXTURE + "Editor" })
        );
        Assert.Equal(EditorActionStatus.Failed, failed.status);
        Assert.Contains("1 of 2 tests failed", failed.message);
        EditorTestResult failure = Assert.Single(Results(host), test => !test.passed);
        Assert.Equal("Expected failure.", failure.message);
        Assert.Contains(nameof(ProjectTestFixtures.EditorReportsAFailure), failure.stackTrace);
        Assert.EndsWith("EditorSeesOpenScenes", Results(host).Single(test => test.passed).id);
    }

    private static IReadOnlyList<EditorTestResult> Results(EditorHost host)
        => Assert.IsAssignableFrom<IReadOnlyList<EditorTestResult>>(
            host.interactions.CaptureQuery(new EditorQueryRequest("test/results")).value
        );
}
