using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Registers an editor extension as a Scene tool.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EditorSceneToolAttribute : Attribute
{
    /// <summary>
    /// Declares the stable routing identity and display metadata.
    /// </summary>
    /// <param name="id">
    /// The globally unique tool identifier.
    /// </param>
    /// <param name="label">
    /// The visible name in the Scene toolbar.
    /// </param>
    /// <param name="modeID">
    /// The stable ID of the Scene mode this tool serves.
    /// </param>
    public EditorSceneToolAttribute(
        string id,
        string label,
        string modeID
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(modeID);
        this.modeID = modeID;
        this.id = id;
        this.label = label;
    }

    /// <summary>
    /// Gets the stable registration ID.
    /// </summary>
    public string id { get; }

    /// <summary>
    /// Gets the visible name in the Scene toolbar.
    /// </summary>
    public string label { get; }

    /// <summary>
    /// Gets the compatible mode registration ID.
    /// </summary>
    public string modeID { get; }

    /// <summary>
    /// Gets or sets the sort order within the toolbar selector.
    /// </summary>
    public int order { get; set; }

    /// <summary>
    /// Gets or sets the optional editor icon identity.
    /// </summary>
    public string? iconID { get; set; }
}
