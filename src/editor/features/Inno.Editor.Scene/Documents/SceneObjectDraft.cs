using Inno.Core.Mathematics;

namespace Inno.Editor.Scene;

/// <summary>
/// Identifies a new object inside its creation batch. The draft has no runtime identity.
/// </summary>
/// <remarks>
/// Configure the draft on the Editor thread before submission. The owner validates and copies
/// its values before publication. Use the receipt's created objects to address the committed object.
/// </remarks>
public sealed class SceneObjectDraft
{
    internal SceneObjectDraft() {}

    /// <summary>
    /// Gets or sets the nonblank initial display name.
    /// </summary>
    public string name { get; set; } = "GameObject";

    /// <summary>
    /// Gets or sets the finite position relative to the captured destination.
    /// </summary>
    public Vector3 localPosition { get; set; }
}
