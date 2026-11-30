using System.Linq;
using Inno.Core.Input;
using Inno.Editor.PlayMode;

namespace Inno.Editor.Hosting.Tests;

public sealed class ProjectTestFixtures
{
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
}
