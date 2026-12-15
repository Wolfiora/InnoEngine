using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Composes settings consumers for hosts with a console and play-mode controller.
/// </summary>
public sealed class SettingsModuleRegistrations
{
    private SettingsModuleRegistrations() {}

    /// <summary>
    /// Gets the full interactive settings module set.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [
            ..consumers,
            EditorModuleRegistration.Create(static () => new EditorFramePacingModule()),
            EditorModuleRegistration.Create(static () => new SettingsWindowModule())
        ];

    /// <summary>
    /// Gets the modules that apply console and job budget changes.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> consumers
        => [
            EditorModuleRegistration.Create(static () => new LoggingModule()),
            EditorModuleRegistration.Create(static () => new EditorJobBudgetModule())
        ];
}
