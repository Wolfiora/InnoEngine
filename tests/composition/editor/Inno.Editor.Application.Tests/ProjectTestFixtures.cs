using System.Linq;
using System.Threading.Tasks;
using Inno.Core.Input;
using Inno.Editor.PlayMode;
using Inno.Editor.ProjectTests;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed class ProjectTestFixtures
{
    private readonly GameScene? m_constructedScene = World.activeScene;

    [EditorTest]
    public void EditorSeesOpenScenes(EditorTestContext context) => context.assert.True(context.scenes.Count > 0, "No open scene.");

    [EditorTest]
    public void EditorReportsAFailure(EditorTestContext context) => context.assert.Fail("Expected failure.");

    [PlayTest(randomSeed = 7)]
    public void PlayStepsAPreviewCopy(PlayTestContext context)
    {
        PreviewCounterSystem system = context.scene.GetSystems().OfType<PreviewCounterSystem>().Single();
        int before = system.count;
        context.Step();
        context.Step(2);
        context.assert.Equal(before + 3, system.count);
        context.assert.Equal(3L, context.frames);
    }

    [PlayTest(randomSeed = 7)]
    public void PlayReplacesOnlyItsOwnScene(PlayTestContext context)
    {
        context.assert.Equal(context.scene, m_constructedScene);
        context.Step();
        context.assert.Equal(context.scene, World.activeScene);
        context.assert.Equal(7, Inno.Runtime.Random.seed);
        GameScene replacement = World.LoadNewScene("Play Test Replacement");
        context.assert.Equal(replacement, World.activeScene);
        context.assert.True(context.scene.isDestroyed, "The original preview scene was not replaced.");
    }

    [EditorTest]
    public void OverloadedCheck() => InvocationProbe.Record("instance");

    [EditorTest]
    public static void StaticPasses() => InvocationProbe.Record(nameof(StaticPasses));

    [EditorTest]
    public static void OverloadedCheck(EditorTestContext context)
    {
        context.assert.True(context is not null, "Missing context.");
        InvocationProbe.Record("static");
    }

    [EditorTest]
    public static void OverloadedCheck(int unsupported) => InvocationProbe.Record("invalid");

    [EditorTest]
    public static int StaticInvalidReturn()
    {
        InvocationProbe.Record(nameof(StaticInvalidReturn));
        return 1;
    }

    [EditorTest]
    public static async void StaticAsyncVoid()
    {
        InvocationProbe.Record(nameof(StaticAsyncVoid));
        await Task.CompletedTask;
    }

    [PlayTest(randomSeed = 7)]
    public static void StaticPlayRuns(PlayTestContext context)
    {
        InvocationProbe.Record(nameof(StaticPlayRuns));
        context.Step();
        context.assert.Equal(1L, context.frames);
    }
}
