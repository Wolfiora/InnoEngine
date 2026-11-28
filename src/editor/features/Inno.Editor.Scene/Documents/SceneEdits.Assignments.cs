using System;
using System.Globalization;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;
using Inno.Scene;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Encodes an intended property value without applying it or creating a history entry.
    /// </summary>
    /// <param name="target">
    /// Borrowed current scene object whose metadata and references define the property contract.
    /// </param>
    /// <param name="propertyName">
    /// Exact persistent property key, never a reflected path or method name.
    /// </param>
    /// <param name="value">
    /// Proposed value assignable to the current declared property type, including null when permitted.
    /// </param>
    /// <returns>
    /// Caller-owned neutral arguments for <see cref="SceneActionIDs.C_SET_PROPERTY"/>.
    /// </returns>
    /// <remarks>
    /// Invoke on the scene owner thread. Read-only or hidden properties, incompatible values and cross-scene references are rejected.
    /// Execution resolves the target and validates these contracts again before applying the value through ordinary scene history.
    /// </remarks>
    public ScenePropertyAssignment CreatePropertyAssignment(
        EngineObject target,
        string propertyName,
        object? value
    ) {
        SerializedProperty property = ResolveEditableProperty(target, propertyName);
        ValidateAssignedValue(target, property, value);
        return new ScenePropertyAssignment
        {
            property = propertyName,
            valueContract = PropertyContract(property.propertyType),
            data = ScenePropertySerialization.EncodeValue(
                target,
                value,
                property.propertyType,
                m_workspace.serialization,
                m_workspace.assets
            )
        };
    }

    internal void ValidatePropertyAssignment(
        EngineObject target,
        ScenePropertyAssignment assignment
    ) {
        ArgumentNullException.ThrowIfNull(assignment);
        SerializedProperty property = ResolveEditableProperty(target, assignment.property);
        if (!string.Equals(PropertyContract(property.propertyType), assignment.valueContract, StringComparison.Ordinal))
        {
            throw new ArgumentException("The property value contract has changed.", nameof(assignment));
        }
        if (assignment.data is null || assignment.data.Length == 0)
        {
            throw new ArgumentException("An encoded property value is required.", nameof(assignment));
        }
    }

    internal void ApplyPropertyAssignment(
        EngineObject target,
        ScenePropertyAssignment assignment
    ) {
        ValidatePropertyAssignment(target, assignment);
        SerializedProperty property = ResolveEditableProperty(target, assignment.property);
        object? value = ScenePropertySerialization.DecodeValue(
            target,
            assignment.data,
            property.propertyType,
            m_workspace.serialization,
            m_workspace.assets
        );
        ValidateAssignedValue(target, property, value);
        _ = ChangeProperty(target, property.name, () => property.SetValue(value), "Change " + property.name);
    }

    private SerializedProperty ResolveEditableProperty(
        EngineObject target,
        string propertyName
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        if (!CanEdit(target) || target is not ISerializable serializable)
        {
            throw new InvalidOperationException("The target does not belong to an editable serialized scene.");
        }
        SerializedProperty property = m_workspace.serialization.GetProperties(serializable)
            .SingleOrDefault(candidate => string.Equals(candidate.name, propertyName, StringComparison.Ordinal))
            ?? throw new ArgumentException($"Property '{propertyName}' is not declared by this target.", nameof(propertyName));
        bool readOnly = !property.canWrite
                        || (property.visibility & PropertyVisibility.Serialize) == 0
                        || (property.visibility & PropertyVisibility.Deserialize) == 0;
        InspectionPropertyState state = InspectionMetadata.Describe(target, propertyName, readOnly);
        if (!state.isVisible || state.isReadOnly)
        {
            throw new InvalidOperationException($"Property '{propertyName}' is not currently editable.");
        }
        return property;
    }

    private static void ValidateAssignedValue(
        EngineObject target,
        SerializedProperty property,
        object? value
    ) {
        Type valueType = Nullable.GetUnderlyingType(property.propertyType) ?? property.propertyType;
        bool incompatible = value is null
                            ? property.propertyType.IsValueType && Nullable.GetUnderlyingType(property.propertyType) is null
                            : !valueType.IsInstanceOfType(value);
        if (incompatible)
        {
            throw new ArgumentException($"Value is incompatible with property '{property.name}'.", nameof(value));
        }
        InspectionPropertyState state = InspectionMetadata.Describe(target, property.name);
        if ((state.minimum.HasValue || state.maximum.HasValue) && value is IConvertible number && value is not string && value is not bool)
        {
            double scalar = number.ToDouble(CultureInfo.InvariantCulture);
            if (!double.IsFinite(scalar) || scalar < state.minimum || scalar > state.maximum)
            {
                throw new ArgumentOutOfRangeException(nameof(value), $"Value is outside the declared range of '{property.name}'.");
            }
        }
    }

    private static string PropertyContract(Type type) => $"{type.Assembly.GetName().Name}/{type.FullName}";
}
