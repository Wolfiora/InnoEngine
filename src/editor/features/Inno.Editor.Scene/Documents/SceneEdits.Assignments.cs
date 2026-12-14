using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Reads a visible root property into a detached editing candidate without changing scene or history state.
    /// </summary>
    /// <param name="target">
    /// Current object in this workspace's presented scene world.
    /// </param>
    /// <param name="propertyName">
    /// Exact declared property name; read-only visible properties may also be captured.
    /// </param>
    /// <returns>
    /// A copied value whose mutable serialized children are detached. Scene and asset references remain
    /// canonical borrowed inputs and must not be modified. Use only on the owner thread and do not retain across reload.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The target or property is not readable in this workspace.
    /// </exception>
    public object? CapturePropertyValue(
        EngineObject target,
        string propertyName
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        if (target.isDestroyed || target is not ISerializable serializable || !m_workspace.scenes.Contains(ResolveOwnerScene(target)))
        {
            throw new ArgumentException("The target is not a current serialized object in this workspace.", nameof(target));
        }
        m_workspace.RefreshPlayProperties(target);
        SerializedProperty property = m_workspace.serialization.GetProperties(serializable)
            .SingleOrDefault(candidate => candidate.name == propertyName)
            ?? throw new ArgumentException("The property is not readable in this workspace.", nameof(propertyName));
        byte[] data = m_scenePropertySerialization.EncodeValue(
            target,
            property.GetValue(),
            property.propertyType,
            m_workspace.serialization,
            m_workspace.assets
        );
        return m_scenePropertySerialization.DecodeValue(
            target,
            data,
            property.propertyType,
            m_workspace.serialization,
            m_workspace.pipeline.ForScope(AssetDeploymentScope.Runtime)
        );
    }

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
    /// <param name="componentName">
    /// Optional public scalar component or Euler axis; null assigns the complete value.
    /// </param>
    /// <returns>
    /// Caller-owned neutral arguments for <see cref="SceneActionIDs.SET_PROPERTY"/>.
    /// </returns>
    /// <remarks>
    /// Invoke on the scene owner thread. Read-only or hidden properties, incompatible values and cross-scene references are rejected.
    /// Execution resolves the target and validates these contracts again before applying the value through ordinary scene history.
    /// </remarks>
    public ScenePropertyAssignment CreatePropertyAssignment(
        EngineObject target,
        string propertyName,
        object? value,
        string? componentName = null
    ) {
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        SerializedProperty property = ResolveEditableProperty(target, propertyName);
        ValidateAssignedValue(target, property, value);
        if (componentName is not null)
        {
            ValidateComponent(property.propertyType, componentName);
            ArgumentNullException.ThrowIfNull(value);
        }
        return new ScenePropertyAssignment
        {
            property = propertyName,
            valueContract = PropertyContract(property.propertyType),
            componentName = componentName,
            data = m_scenePropertySerialization.EncodeValue(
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
        Type type = target is MissingGameComponent or MissingGameSystem
                    ? ResolveDetachedType(target, assignment.property)
                    : ResolveEditableProperty(target, assignment.property).propertyType;
        string contract = PropertyContract(type);
        if (!string.Equals(contract, assignment.valueContract, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                string.IsNullOrEmpty(assignment.valueContract)
                ? $"Property '{assignment.property}' requires the value contract '{contract}' reported by scene/properties."
                : $"The value contract of property '{assignment.property}' is '{contract}', not '{assignment.valueContract}'.",
                nameof(assignment)
            );
        }
        if (assignment.data is null || (assignment.data.Length == 0) == (assignment.json is null))
        {
            throw new ArgumentException("Exactly one binary or JSON property value is required.", nameof(assignment));
        }
        if (assignment.json is not null && (assignment.json.Length == 0 || assignment.json.Length > 1_048_576))
        {
            throw new ArgumentException("A bounded JSON property value is required.", nameof(assignment));
        }
        if (assignment.componentName is not null)
        {
            ValidateComponent(type, assignment.componentName);
        }
    }

    internal void ApplyPropertyAssignments(
        IReadOnlyList<EngineObject> targets,
        ScenePropertyAssignment assignment,
        string? mergeKey,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0)
        {
            throw new ArgumentException("A property assignment requires an explicit target.", nameof(targets));
        }
        var prepared = new List<(EngineObject target, SerializedProperty property, object? value)>(targets.Count);
        List<(EngineObject target, ScenePropertyValueDelta delta)> detached = [];
        List<(EngineObject target, byte[] state)> elements = [];
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        IAssetReferenceResolver assets = m_workspace.pipeline.ForScope(AssetDeploymentScope.Runtime);
        foreach (EngineObject target in targets.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (assignment.componentName is not null)
            {
                m_workspace.RefreshPlayProperties(target);
            }
            ValidatePropertyAssignment(target, assignment);
            if (target is MissingGameComponent or MissingGameSystem)
            {
                Type type = ResolveDetachedType(target, assignment.property);
                object? proposed = ReadDetachedValue(target, assignment, type, assets);
                if (m_workspace.IsDetachedPlayTarget(target))
                {
                    detached.Add((target, PrepareDetachedDelta(target, assignment.property, type, proposed)));
                }
                else
                {
                    byte[] current = target is MissingGameComponent component
                                     ? component.CaptureSerializedState()
                                     : ((MissingGameSystem)target).CaptureSerializedState();
                    byte[] updated = m_scenePropertySerialization.ReplaceDetachedProperty(
                        target,
                        current,
                        assignment.property,
                        type,
                        proposed,
                        m_workspace.serialization,
                        assets
                    );
                    elements.Add((target, updated));
                }
                continue;
            }
            SerializedProperty property = ResolveEditableProperty(target, assignment.property);
            byte[] data = assignment.json is string json
                          ? m_scenePropertySerialization.EncodeValue(
                              target,
                              m_editorValueCodec.ReadJson(
                                  json,
                                  property.propertyType,
                                  m_workspace.serialization,
                                  new ScenePropertyReferences(ResolveOwnerScene(target), m_workspace, m_interactions)
                              ),
                              property.propertyType,
                              m_workspace.serialization,
                              m_workspace.assets
                          )
                          : assignment.data;
            object? value = m_scenePropertySerialization.DecodeValue(
                target,
                data,
                property.propertyType,
                m_workspace.serialization,
                assets
            );
            ValidateAssignedValue(target, property, value);
            if (assignment.componentName is not null)
            {
                ArgumentNullException.ThrowIfNull(value);
                object current = property.GetValue()
                                 ?? Activator.CreateInstance(Nullable.GetUnderlyingType(property.propertyType) ?? property.propertyType)!;
                value = CopyComponent(value, current, assignment.componentName);
                ValidateAssignedValue(target, property, value);
            }
            prepared.Add((target, property, value));
        }
        string historyName = "Change " + assignment.property;
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(historyName);
        foreach ((EngineObject target, SerializedProperty property, object? value) in prepared)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = ChangeProperty(target, property.name, () => property.SetValue(value), historyName, mergeKey);
        }
        foreach ((EngineObject target, byte[] state) in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ApplySerializedProperties(target, GetElementType(target), state);
        }
        foreach ((EngineObject target, ScenePropertyValueDelta delta) in detached)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (delta.before.AsSpan().SequenceEqual(delta.after))
            {
                continue;
            }
            ScenePropertyHistoryData history = ScenePropertyHistoryData.Create(target.identity.persistentID, delta.propertyName, [delta]);
            var change = new EditorHistoryChange(
                SceneHistoryKinds.PROPERTY,
                EditorHistoryPayload.FromBytes(history.Encode()),
                mergeKey
            );
            m_workspace.InspectDetached(target, delta.after);
            RecordWithRollback(
                () => m_interactions.history.RecordApplied(historyName, change),
                () => m_workspace.InspectDetached(target, delta.before)
            );
        }
        transaction.Commit();
    }

    private Type ResolveDetachedType(
        EngineObject target,
        string property
    ) {
        if (!CanEdit(target) || !m_interactions.TryGetModule(out SceneQueries? queries) || queries is null)
        {
            throw new InvalidOperationException("The current script target cannot be edited.");
        }
        Type type = queries.ResolveDetachedProperty(target, property);
        if (m_workspace.IsDetachedPlayTarget(target) && (type == typeof(GameObject) || typeof(AssetObject).IsAssignableFrom(type)))
        {
            throw new ArgumentException("The property is unavailable for direct assignment in this world.", nameof(property));
        }
        return type;
    }

    private object? ReadDetachedValue(
        EngineObject target,
        ScenePropertyAssignment assignment,
        Type type,
        IAssetReferenceResolver assets
    ) => assignment.json is string json
         ? m_editorValueCodec.ReadJson(
             json,
             type,
             m_workspace.serialization,
             new ScenePropertyReferences(ResolveOwnerScene(target), m_workspace, m_interactions)
         )
         : m_scenePropertySerialization.DecodeValue(target, assignment.data, type, m_workspace.serialization, assets);

    private ScenePropertyValueDelta PrepareDetachedDelta(
        EngineObject target,
        string property,
        Type type,
        object? value
    ) {
        SerializationRegistry serialization = m_workspace.serialization;
        SerializationPropertySnapshot current = m_workspace.ReadDetachedPlayProperties(target)
            .Single(member => member.name == property);
        return new ScenePropertyValueDelta(
            current.name,
            serialization.EncodePropertySnapshots([current]),
            serialization.EncodeDetachedProperty(current.name, type, value)
        );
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
        InspectionPropertyState state = m_inspectionMetadata.Describe(target, propertyName, readOnly);
        if (!state.isVisible)
        {
            string prerequisites = string.Join(", ", state.conditionMembers.Select(static name => $"'{name}'"));
            throw new InvalidOperationException(
                $"Property '{propertyName}' is hidden by Inspector conditions on {prerequisites}; assign those members first."
            );
        }
        if (state.isReadOnly)
        {
            throw new InvalidOperationException($"Property '{propertyName}' is read-only.");
        }
        return property;
    }

    private void ValidateAssignedValue(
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
        InspectionPropertyState state = m_inspectionMetadata.Describe(target, property.name);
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
