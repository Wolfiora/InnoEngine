using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Registers an editor extension as a Scene mode.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EditorSceneModeAttribute : Attribute
{
    /// <summary>
    /// Declares the stable routing identity and display metadata.
    /// </summary>
    /// <param name="id">
    /// The globally unique mode identifier.
    /// </param>
    /// <param name="label">
    /// The visible name in the Scene toolbar.
    /// </param>
    public EditorSceneModeAttribute(
        string id,
        string label
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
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
    /// Gets or sets the sort order within the toolbar selector.
    /// </summary>
    public int order { get; set; }

    /// <summary>
    /// Gets or sets the optional editor icon identity.
    /// </summary>
    public string? iconID { get; set; }
}
