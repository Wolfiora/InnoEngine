using System.Text.Json.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Identifies one unambiguous component on the selected object. Reacquire after a selection or generation change.
/// </summary>
public sealed class SceneSelectionMatch
{
    [JsonConstructor]
    internal SceneSelectionMatch(
        SceneNode component,
        ulong version
    ) {
        this.component = component;
        this.version = version;
    }

    /// <summary>
    /// Gets the exact detached component, including its owning object and scene.
    /// </summary>
    public SceneNode component { get; }

    /// <summary>
    /// Gets the selection version sampled with this match.
    /// </summary>
    public ulong version { get; }

    internal SceneAuthoringClient? client { get; set; }
}
