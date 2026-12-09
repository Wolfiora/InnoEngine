using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Registers a custom Inspector field for one exact target type and property.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class EditorPropertyDrawerAttribute : Attribute
{
    /// <summary>
    /// Declares the property rendered by this drawer.
    /// </summary>
    /// <param name="targetType">
    /// The exact type of the inspected object.
    /// </param>
    /// <param name="property">
    /// The serialized property name used by Inspector queries and actions.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The property name is empty.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The target type is null.
    /// </exception>
    public EditorPropertyDrawerAttribute(
        Type targetType,
        string property
    ) {
        ArgumentNullException.ThrowIfNull(targetType);
        ArgumentException.ThrowIfNullOrWhiteSpace(property);
        this.targetType = targetType;
        this.property = property;
    }

    /// <summary>
    /// Gets the exact inspected type.
    /// </summary>
    public Type targetType { get; }

    /// <summary>
    /// Gets the serialized property name.
    /// </summary>
    public string property { get; }
}
