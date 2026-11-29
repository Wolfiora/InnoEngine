using System;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Initializes an isolated scene copy using a plugin-defined neutral state payload.
/// </summary>
/// <remarks>
/// Declare a stable type identity and a public parameterless constructor. Discovery uses the existing type
/// catalog. Initialization runs on the preview owner thread inside its RuntimeSession execution scope,
/// before scene activation and its first tick. The candidate is not loaded yet: mutate its ordinary members,
/// but do not load it, retain it, start unowned work or use APIs requiring a loaded scene.
/// Exceptions reject this candidate without stopping previously published previews.
/// </remarks>
public abstract class EditorPreviewInitializer
{
    /// <summary>
    /// Applies initial values to the preview's ordinary GameObject, Component and GameSystem instances.
    /// </summary>
    /// <param name="scene">
    /// The isolated copy; it belongs to the preview and must not be retained.
    /// </param>
    /// <param name="initialState">
    /// Borrowed state bytes valid for this synchronous callback only.
    /// </param>
    protected abstract void Initialize(
        GameScene scene,
        ReadOnlyMemory<byte> initialState
    );

    internal void Apply(
        GameScene scene,
        ReadOnlyMemory<byte> initialState
    ) => Initialize(scene, initialState);
}
