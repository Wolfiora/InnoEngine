using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Application;

/// <summary>
/// Provides built-in modules for hosts composing the Application feature.
/// </summary>
public sealed class ApplicationModuleRegistrations
{
    private ApplicationModuleRegistrations() {}

    /// <summary>
    /// Gets factories for a fresh feature generation.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [
            EditorModuleRegistration.Create(static () => new EditorPlayLogRetention())
        ];
}
