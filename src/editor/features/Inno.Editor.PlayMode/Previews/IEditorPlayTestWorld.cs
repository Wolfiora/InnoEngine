using Inno.Scene;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Exposes only the isolated scene, fixed frame stepping and virtual input during a Play test.
/// </summary>
public interface IEditorPlayTestWorld
{
    /// <summary>
    /// Gets the isolated scene while the scope is active.
    /// </summary>
    GameScene scene { get; }

    /// <summary>
    /// Advances the isolated world by fixed frames.
    /// </summary>
    /// <param name="frames">
    /// The frame count, between one and <see cref="EditorFrameStep.C_MAX_FRAMES"/>.
    /// </param>
    void Step(int frames);

    /// <summary>
    /// Delivers a virtual device event to the isolated world.
    /// </summary>
    /// <param name="input">
    /// The event to deliver.
    /// </param>
    void Input(EditorRuntimeInput input);
}
