using System;

namespace Inno.Editor.Inspection.ImGui;

/// <summary>
/// Associates a property drawer with a declared property type.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class PropertyDrawerAttribute : Attribute
{
    /// <summary>
    /// Creates a property drawer registration.
    /// </summary>
    /// <param name="targetType">
    /// The declared serialized property type handled by the drawer.
    /// </param>
    /// <param name="useForChildren">
    /// Whether the drawer may handle assignable derived property types.
    /// </param>
    /// <param name="priority">
    /// The tie-breaking priority after exactness and inheritance distance.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="targetType"/> is <see langword="null"/>.
    /// </exception>
    public PropertyDrawerAttribute(
        Type targetType,
        bool useForChildren = false,
        int priority = 0
    ) {
        ArgumentNullException.ThrowIfNull(targetType);
        this.targetType = targetType;
        this.useForChildren = useForChildren;
        this.priority = priority;
    }

    /// <summary>
    /// Gets the declared property type handled by the drawer.
    /// </summary>
    public Type targetType { get; }

    /// <summary>
    /// Gets whether assignable derived types are accepted.
    /// </summary>
    public bool useForChildren { get; }

    /// <summary>
    /// Gets the tie-breaking registration priority.
    /// </summary>
    public int priority { get; }
}
