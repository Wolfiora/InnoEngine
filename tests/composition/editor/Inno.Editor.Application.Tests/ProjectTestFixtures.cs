using System.Linq;
using System.Threading.Tasks;
using Inno.Core.Input;
using Inno.Editor.PlayMode;
using Inno.Editor.ProjectTests;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed class ProjectTestFixtures
{
    private readonly GameScene? m_constructedScene = SceneManager.activeScene;

    public static int staticEditorInvocationCount { get; set; }

    public static int staticPlayInvocationCount { get; set; }

    public static int staticInvalidInvocationCount { get; set; }

    public static int staticAsyncVoidInvocationCount { get; set; }

    public static string overloadedInvocation { get; set; } = string.Empty;

    [EditorTest]
    public void EditorSeesOpenScenes(EditorTestContext context) => TestAssert.True(context.scenes.Count > 0, "No open scene.");

    [EditorTest]
    public void EditorReportsAFailure() => TestAssert.Fail("Expected failure.");

    [PlayTest(randomSeed = 7)]
    public void PlayStepsAPreviewCopy(PlayTestContext context)
    {
        PreviewCounterSystem system = context.scene.GetSystems().OfType<PreviewCounterSystem>().Single();
        int before = system.count;
        context.Step();
        context.Step(2);
        TestAssert.Equal(before + 3, system.count);
        TestAssert.Equal(3L, context.frames);
    }

    [PlayTest(randomSeed = 7)]
    public void PlayReplacesOnlyItsOwnScene(PlayTestContext context)
    {
        TestAssert.Equal(context.scene, m_constructedScene);
        context.Step();
        TestAssert.Equal(context.scene, SceneManager.activeScene);
        TestAssert.Equal(7, Inno.Runtime.Random.seed);
        GameScene replacement = SceneManager.LoadNewScene("Play Test Replacement");
        TestAssert.Equal(replacement, SceneManager.activeScene);
        TestAssert.True(context.scene.isDestroyed, "The original preview scene was not replaced.");
    }

    [EditorTest]
    public void OverloadedCheck() => overloadedInvocation = "instance";

    [EditorTest]
    public static void StaticPasses() => staticEditorInvocationCount++;

    [EditorTest]
    public static void OverloadedCheck(EditorTestContext context)
    {
        TestAssert.True(context is not null, "Missing context.");
        overloadedInvocation = "static";
    }

    [EditorTest]
    public static void OverloadedCheck(int unsupported) => overloadedInvocation = "invalid";

    [EditorTest]
    public static int StaticInvalidReturn()
    {
        staticInvalidInvocationCount++;
        return 1;
    }

    [EditorTest]
    public static async void StaticAsyncVoid()
    {
        staticAsyncVoidInvocationCount++;
        await Task.CompletedTask;
    }

    [PlayTest(randomSeed = 7)]
    public static void StaticPlayRuns(PlayTestContext context)
    {
        staticPlayInvocationCount++;
        context.Step();
        TestAssert.Equal(1L, context.frames);
    }
}
