using System;
using Inno.Core.Input;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Drives the paused preview world of a Play test through the shared <c>runtime/input</c> and <c>preview/step</c> actions.
/// </summary>
public sealed class PlayTestContext
{
    private readonly EditorPreviewModule m_previews;
    private readonly Guid m_clientID;

    internal PlayTestContext(
        EditorPreviewModule previews,
        Guid clientID,
        GameScene scene
    ) {
        m_previews = previews;
        m_clientID = clientID;
        this.scene = scene;
    }

    /// <summary>
    /// Gets the preview copy of the tested scene.
    /// </summary>
    public GameScene scene { get; }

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
        if (frames is < 1 or > EditorFrameStep.C_MAX_FRAMES)
        {
            throw new ArgumentOutOfRangeException(nameof(frames), $"Frames must be between 1 and {EditorFrameStep.C_MAX_FRAMES}.");
        }
        Require(EditorPreviewActionIDs.C_STEP, m_previews.Step(scene, m_clientID, frames, pause: false));
        this.frames += frames;
    }

    /// <summary>
    /// Injects one virtual device event that the world reads on its next frame.
    /// </summary>
    /// <param name="input">
    /// The device event.
    /// </param>
    public void Input(EditorRuntimeInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        EditorActionResult? refusal = m_previews.FindViewport(scene, m_clientID, out string? viewportID);
        if (refusal is not null)
        {
            Require(PlayModeInteractionIDs.C_INPUT, refusal);
        }
        if (m_previews.inputs is not EditorViewportInputs inputs
            || !inputs.Deliver(viewportID!, InjectRuntimeInputAction.CreateEvent(input))
        ) {
            throw new InvalidOperationException("The test preview has no input endpoint in this host.");
        }
    }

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

    private static void Require(
        string action,
        EditorActionResult result
    ) {
        if (!result.succeeded)
        {
            throw new InvalidOperationException($"{action} failed: {result.message}");
        }
    }
}
