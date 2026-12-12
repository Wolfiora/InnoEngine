using Inno.Runtime;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Supplies the active Play session to Editor host features.
/// </summary>
public interface IEditorPlayModeRuntime
{
    /// <summary>
    /// Gets the active session borrowed for the current Editor operation, or null outside Play Mode.
    /// </summary>
    RuntimeSession? session { get; }
}
