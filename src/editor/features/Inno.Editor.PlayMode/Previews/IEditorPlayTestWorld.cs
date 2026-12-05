using System;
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
    /// Gets the current renderer-owned generation of the isolated Preview output, or zero while unavailable.
    /// Refresh this value after an output resize before acquiring focus or sending input.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The scoped Preview has ended or does not provide an input endpoint.
    /// </exception>
    ulong outputGeneration { get; }

    /// <summary>
    /// Advances the isolated world by fixed frames.
    /// </summary>
    /// <param name="frames">
    /// The frame count, between one and <see cref="EditorFrameStep.C_MAX_FRAMES"/>.
    /// </param>
    void Step(int frames);

    /// <summary>
    /// Applies a virtual device event or focus operation to the isolated world.
    /// </summary>
    /// <param name="input">
    /// The event or focus operation to apply. Use <see cref="outputGeneration"/> and explicitly acquire focus
    /// before delivering ordinary device events.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="input"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The input cannot be applied because the scoped Preview is inactive, the output is unavailable or stale,
    /// or the test does not own virtual focus.
    /// </exception>
    void Input(EditorRuntimeInput input);
}
