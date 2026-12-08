using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Registers a custom Inspector body for a type.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class EditorInspectorAttribute : Attribute
{
    /// <summary>
    /// Declares the inspected type and whether derived classes use this layout.
    /// </summary>
    /// <param name="targetType">
    /// The class whose Inspector body can use this layout.
    /// </param>
    /// <param name="includeDerived">
    /// Whether to match derived classes when there is no closer registration.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The target type is not a closed class type.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The target type is null.
    /// </exception>
    public EditorInspectorAttribute(
        Type targetType,
        bool includeDerived = false
    ) {
        ArgumentNullException.ThrowIfNull(targetType);
        if (!targetType.IsClass || targetType.ContainsGenericParameters)
        {
            throw new ArgumentException("An Inspector target must be a closed class type.", nameof(targetType));
        }
        this.targetType = targetType;
        this.includeDerived = includeDerived;
    }

    /// <summary>
    /// Gets the inspected class.
    /// </summary>
    public Type targetType { get; }

    /// <summary>
    /// Gets whether the declaration also matches derived classes.
    /// </summary>
    public bool includeDerived { get; }
}
