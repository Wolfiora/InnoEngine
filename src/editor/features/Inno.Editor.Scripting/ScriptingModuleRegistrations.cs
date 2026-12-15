using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

/// <summary>
/// Provides built-in modules for hosts composing the Scripting feature.
/// </summary>
public sealed class ScriptingModuleRegistrations
{
    private ScriptingModuleRegistrations() {}

    /// <summary>
    /// Gets factories for a fresh feature generation.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [
            EditorModuleRegistration.Create(static () => new EditorScripting()),
            EditorModuleRegistration.Create(static () => new CSharpTextLanguage())
        ];
}
