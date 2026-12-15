using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

/// <summary>
/// Provides built-in modules for hosts composing the Automation feature.
/// </summary>
public sealed class AutomationModuleRegistrations
{
    private AutomationModuleRegistrations() {}

    /// <summary>
    /// Gets factories for a fresh feature generation.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [
            EditorModuleRegistration.Create(static () => new EditorAutomationModule())
        ];
}
