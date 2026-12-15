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
    /// Gets the preview module for hosts without a play loop.
    /// </summary>
    public static EditorModuleRegistration preview => EditorModuleRegistration.Create(static () => new EditorPreviewModule());

    /// <summary>
    /// Gets the play loop module for hosts without previews.
    /// </summary>
    public static EditorModuleRegistration play => EditorModuleRegistration.Create(static () => new EditorPlayModeModule());

    /// <summary>
    /// Gets factories for a fresh feature generation.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [play, preview];
}
