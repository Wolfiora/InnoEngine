using System;
using System.Reflection;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;

namespace Inno.Editor.Inspection.ImGui;

/// <summary>
/// Carries the mutable presentation state of one attribute-annotated Inspector property.
/// </summary>
public sealed class InspectorAttributeDrawContext
{
    private Attribute m_attribute = null!;

    internal InspectorAttributeDrawContext(
        object owner,
        MemberInfo member,
        SerializedProperty? property,
        string path,
        string label,
        bool isReadOnly
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(label);
        this.owner = owner;
        this.member = member;
        this.property = property;
        this.path = string.IsNullOrWhiteSpace(path)
                    ? throw new ArgumentException("The property path is required.", nameof(path))
                    : path;
        this.label = label;
        InspectionPropertyState metadata = InspectionMetadata.Describe(owner, member.Name, isReadOnly);
        this.isReadOnly = metadata.isReadOnly;
        this.isVisible = metadata.isVisible;
        this.label = metadata.label == member.Name ? label : metadata.label;
        this.tooltip = metadata.tooltip;
        this.minimum = metadata.minimum;
        this.maximum = metadata.maximum;
    }

    /// <summary>
    /// Gets the object that owns the annotated member.
    /// </summary>
    public object owner { get; }

    /// <summary>
    /// Gets the reflected field or property carrying the current attribute.
    /// </summary>
    public MemberInfo member { get; }

    /// <summary>
    /// Gets the root serialized property when one is available.
    /// </summary>
    public SerializedProperty? property { get; }

    /// <summary>
    /// Gets the stable Inspector control path.
    /// </summary>
    public string path { get; }

    /// <summary>
    /// Gets the attribute currently invoking a drawer.
    /// </summary>
    public Attribute attribute => m_attribute;

    /// <summary>
    /// Gets or sets whether the complete property row is visible.
    /// </summary>
    public bool isVisible { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the property control is read-only in the Inspector.
    /// </summary>
    public bool isReadOnly { get; set; }

    /// <summary>
    /// Gets or sets the visible property label.
    /// </summary>
    public string label { get; set; }

    /// <summary>
    /// Gets or sets optional hover help for the property label.
    /// </summary>
    public string tooltip { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets an optional inclusive numeric lower bound.
    /// </summary>
    public double? minimum { get; set; }

    /// <summary>
    /// Gets or sets an optional inclusive numeric upper bound.
    /// </summary>
    public double? maximum { get; set; }

    /// <summary>
    /// Reads a sibling field or property from the current owner, including non-public base members.
    /// </summary>
    /// <param name="memberName">
    /// Exact CLR member name.
    /// </param>
    /// <returns>
    /// The current sibling value.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the sibling is absent, ambiguous, indexed, or unreadable.
    /// </exception>
    public object? GetSiblingValue(string memberName) => InspectionMetadata.ReadSiblingValue(owner, memberName);

    internal void SelectAttribute(Attribute value) => m_attribute = value ?? throw new ArgumentNullException(nameof(value));
}
