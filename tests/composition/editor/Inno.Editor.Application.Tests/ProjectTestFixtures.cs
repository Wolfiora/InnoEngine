using System.Linq;
using Inno.Core.Input;
using Inno.Editor.ProjectTests;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed class ProjectTestFixtures
{
    private readonly GameScene? m_constructedScene = SceneManager.activeScene;

    [EditorTest]
    public void EditorSeesOpenScenes(EditorTestContext context) => TestAssert.True(context.scenes.Count > 0, "No open scene.");

    [EditorTest]
    public void EditorReportsAFailure() => TestAssert.Fail("Expected failure.");

    [PlayTest(randomSeed = 7)]
    public void PlayStepsAPreviewCopy(PlayTestContext context)
    {
        PreviewCounterSystem system = context.scene.GetSystems().OfType<PreviewCounterSystem>().Single();
        int before = system.count;
        context.KeyDown(KeyCode.A);
        context.Step();
        TestAssert.True(system.keyDown, "The preview did not read the injected key.");
        context.KeyUp(KeyCode.A);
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
}
