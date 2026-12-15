using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Provides built-in modules for hosts composing the ProjectTests feature.
/// </summary>
public sealed class ProjectTestsModuleRegistrations
{
    private ProjectTestsModuleRegistrations() {}

    /// <summary>
    /// Gets factories for a fresh feature generation.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [
            EditorModuleRegistration.Create(static () => new EditorTestModule())
        ];
}
