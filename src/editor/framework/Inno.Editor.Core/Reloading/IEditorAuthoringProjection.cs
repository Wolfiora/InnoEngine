using Inno.Extensibility.Reload;
using Inno.Scripting.Reload;

namespace Inno.Editor.Core;

/// <summary>
/// Projects detached authoring contributions into a host-owned registry.
/// </summary>
public interface IEditorAuthoringProjection
{
    /// <summary>
    /// Validates declarations and prepares a reversible registry replacement.
    /// </summary>
    /// <param name="session">
    /// Current authoring connection.
    /// </param>
    /// <param name="manifest">
    /// The candidate contributions.
    /// </param>
    /// <returns>
    /// A change owned by the generation coordinator.
    /// </returns>
    IGenerationChange Prepare(
        ScriptAuthoringSession session,
        AuthoringManifest manifest
    );
}
