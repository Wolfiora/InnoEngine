using Inno.Core.Mathematics;
using Inno.Scene;
using Inno.Scene.Layers;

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

    /// <summary>
    /// Gets or sets the nonblank initial tag. Submission trims surrounding whitespace.
    /// </summary>
    public string tag { get; set; } = GameObject.DEFAULT_TAG;

    /// <summary>
    /// Gets or sets the initial layer, defaulting to the built-in layer at slot zero.
    /// </summary>
    public GameLayer layer { get; set; }
}
