using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Provides built-in modules for hosts composing the Scene feature.
/// </summary>
public sealed class SceneModuleRegistrations
{
    private SceneModuleRegistrations() {}

    /// <summary>
    /// Gets factories for a fresh feature generation.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [
            EditorModuleRegistration.Create(static () => new EditorSceneWorkspace()),
            EditorModuleRegistration.Create(static () => new SceneQueries()),
            EditorModuleRegistration.Create(static () => new SceneEdits())
        ];
}
