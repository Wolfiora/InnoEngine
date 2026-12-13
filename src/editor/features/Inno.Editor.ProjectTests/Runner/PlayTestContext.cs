using System;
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
    /// Gets the assertion operations for this test.
    /// </summary>
    public TestAssert assert { get; } = new();

    /// <summary>
    /// Gets the preview copy of the tested scene.
    /// </summary>
    public GameScene scene => m_world.scene;

    /// <summary>
    /// Gets the current renderer-owned output generation of the scoped Preview, or zero while unavailable.
    /// Refresh this value after an output resize before acquiring focus or sending input.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The scoped Preview has ended or does not provide an input endpoint.
    /// </exception>
    public ulong outputGeneration => m_world.outputGeneration;

    /// <summary>
    /// Gets the number of frames advanced by this test.
    /// </summary>
    public long frames { get; private set; }

    /// <summary>
    /// Advances the preview world by fixed frames.
    /// </summary>
    /// <param name="frames">
    /// The number of frames, from one through <see cref="EditorFrameStep.MAX_FRAMES"/>.
    /// </param>
    public void Step(int frames = 1)
    {
        m_world.Step(frames);
        this.frames += frames;
    }

    /// <summary>
    /// Applies one virtual event or focus operation to the preview.
    /// </summary>
    /// <param name="input">
    /// The event or focus operation. Acquire focus with the current output generation before ordinary input.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="input"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The preview output is unavailable or stale, the test does not own virtual focus, or the preview scope has ended.
    /// </exception>
    public void Input(EditorRuntimeInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        m_world.Input(input);
    }

    /// <summary>
    /// Presses a key.
    /// </summary>
    /// <param name="key">
    /// The key to press.
    /// </param>
    /// <remarks>
    /// Virtual focus must already be acquired. This method does not acquire focus.
    /// </remarks>
    public void KeyDown(KeyCode key)
        => Input(new EditorRuntimeInput
        {
            kind = EditorRuntimeInputKind.KeyDown,
            key = key,
            outputGeneration = outputGeneration
        });

    /// <summary>
    /// Releases a key.
    /// </summary>
    /// <param name="key">
    /// The key to release.
    /// </param>
    /// <remarks>
    /// Virtual focus must already be acquired. This method does not acquire focus.
    /// </remarks>
    public void KeyUp(KeyCode key)
        => Input(new EditorRuntimeInput
        {
            kind = EditorRuntimeInputKind.KeyUp,
            key = key,
            outputGeneration = outputGeneration
        });
}
