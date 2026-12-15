using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Provides built-in modules for hosts composing the PlayMode feature.
/// </summary>
public sealed class PlayModeModuleRegistrations
{
    private PlayModeModuleRegistrations() {}

    /// <summary>
    /// Gets factories for a fresh feature generation.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [
            EditorModuleRegistration.Create(static () => new EditorPlayModeModule()),
            EditorModuleRegistration.Create(static () => new EditorPreviewModule())
        ];
}
