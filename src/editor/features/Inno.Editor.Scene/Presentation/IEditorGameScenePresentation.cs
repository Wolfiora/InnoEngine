using System;
using Inno.References;

namespace Inno.Editor.Scene;

/// <summary>
/// Supplies the scene set that represents the game to Editor viewport consumers without exposing
/// runtime-session ownership.
/// </summary>
public interface IEditorGameScenePresentation
{
    /// <summary>
    /// Captures one coherent game-scene presentation for the current Editor frame.
    /// </summary>
    /// <returns>
    /// A caller-owned identity scope for the Edit scenes while not playing and the isolated Play scenes
    /// after Play Mode commits. Dispose it after consumption; it retains no scene instances and stale
    /// identities never resolve to a replacement session or generation.
    /// </returns>
    ContentReadScope Capture();

    /// <summary>
    /// Checks whether the captured active scene contains a component assignable to the given type.
    /// </summary>
    /// <param name="content">
    /// The current caller-owned scene presentation scope.
    /// </param>
    /// <param name="componentType">
    /// The type to match.
    /// </param>
    /// <returns>
    /// Whether a matching component exists in the active scene.
    /// </returns>
    bool ContainsActiveSceneComponent(
        ContentReadScope content,
        Type componentType
    );
}
