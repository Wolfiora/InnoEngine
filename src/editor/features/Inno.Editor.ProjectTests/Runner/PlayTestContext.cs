using Inno.Core.Input;
using Inno.Editor.PlayMode;
using Inno.Scene;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Drives the paused preview world of a Play test through the shared <c>runtime/input</c> and <c>preview/step</c> actions.
/// </summary>
public sealed class PlayTestContext
{
    private readonly IEditorPlayTestWorld m_world;

    internal PlayTestContext(IEditorPlayTestWorld world)
    {
        m_world = world;
    }

    /// <summary>
    /// Gets the preview copy of the tested scene.
    /// </summary>
    public GameScene scene => m_world.scene;

    /// <summary>
    /// Gets the number of frames advanced by this test.
    /// </summary>
    public long frames { get; private set; }

    /// <summary>
    /// Advances the preview world by fixed frames.
    /// </summary>
    /// <param name="frames">
    /// The number of frames, from one through <see cref="EditorFrameStep.C_MAX_FRAMES"/>.
    /// </param>
    public void Step(int frames = 1)
    {
        m_world.Step(frames);
        this.frames += frames;
    }

    /// <summary>
    /// Injects one virtual device event that the world reads on its next frame.
    /// </summary>
    /// <param name="input">
    /// The device event.
    /// </param>
    public void Input(EditorRuntimeInput input) => m_world.Input(input);

    /// <summary>
    /// Presses a key.
    /// </summary>
    /// <param name="key">
    /// The key to press.
    /// </param>
    public void KeyDown(KeyCode key) => Input(new EditorRuntimeInput { kind = EditorRuntimeInputKind.KeyDown, key = key });

    /// <summary>
    /// Releases a key.
    /// </summary>
    /// <param name="key">
    /// The key to release.
    /// </param>
    public void KeyUp(KeyCode key) => Input(new EditorRuntimeInput { kind = EditorRuntimeInputKind.KeyUp, key = key });
}
