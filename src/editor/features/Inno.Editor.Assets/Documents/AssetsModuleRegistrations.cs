using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

/// <summary>
/// Provides built-in modules for hosts composing the Assets feature.
/// </summary>
public sealed class AssetsModuleRegistrations
{
    private AssetsModuleRegistrations() {}

    /// <summary>
    /// Gets factories for a fresh feature generation.
    /// </summary>
    public static IReadOnlyList<EditorModuleRegistration> modules
        => [
            EditorModuleRegistration.Create(static () => new CSharpSourceDocuments())
        ];
}
