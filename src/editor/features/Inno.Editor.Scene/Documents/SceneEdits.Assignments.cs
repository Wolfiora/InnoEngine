using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    internal void ValidatePropertyAssignment(
        EngineObject target,
        ScenePropertyAssignment assignment
    ) {
        if (m_workspace.playHierarchy is not null)
        {
            throw new InvalidOperationException("Worker properties require an exact projected target.");
        }
        if (IsConvertedProperty(target, assignment.property))
        {
            ScenePropertySnapshot? row = m_queries.GetProperties(EditorObjectReference.Capture(target), count: 1000)
                .FirstOrDefault(item => item.inspection.name == assignment.property);
            if (row is not { canWrite: true } || !CanEditLocal(target)
                || assignment.componentName is { } key && !row.contracts[0].members.Any(member => member.name == key && member.canDecode)
                || assignment.json is not { Length: > 0 and <= 1_048_576 }
                || row.contracts[0].contract != assignment.valueContract
                || assignment.expectedJson is not null && assignment.expectedJson != row.json
            ) {
                throw new ArgumentException("The converted property is unavailable, read-only or stale.", nameof(assignment));
            }
            return;
        }
        Type type = target is MissingGameBehavior or MissingGameSystem
                    ? ResolveDetachedType(target, assignment.property, out _)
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
        if (assignment.json is not { Length: > 0 and <= 1_048_576 })
        {
            throw new ArgumentException("A bounded JSON property value is required.", nameof(assignment));
        }
        if (assignment.componentName is not null)
        {
            ValidateComponent(type, assignment.componentName);
        }
    }

    private SceneEditResult ApplyLocalProperties(
        IReadOnlyList<EngineObject> targets,
        IReadOnlyList<ScenePropertyAssignment> assignments,
        string? mergeKey,
        IReadOnlyDictionary<EditorObjectReference, AuthoringElement>? converted,
        CancellationToken cancellationToken
    ) {
        try
        {
            if (targets.Count == 0)
            {
                return new(SceneEditStatus.Rejected, "A property assignment requires an explicit target.");
            }
            using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
            IAssetReferenceResolver assets = m_workspace.pipeline.ForScope(AssetDeploymentScope.Runtime);
            List<(EngineObject target, SerializedProperty property, object? value, string? component)> prepared = [];
            List<(EngineObject target, byte[] state, IReadOnlyDictionary<Guid, Guid>? assets)> elements = [];
            foreach (EngineObject target in targets)
            {
                AuthoringElement? candidate = converted?.GetValueOrDefault(EditorObjectReference.Capture(target));
                byte[]? state = candidate?.properties;
                foreach (ScenePropertyAssignment assignment in assignments)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ValidatePropertyAssignment(target, assignment);
                    if (target is MissingGameBehavior or MissingGameSystem)
                    {
                        if (IsConvertedProperty(target, assignment.property))
                        {
                            if (candidate is null)
                            {
                                throw new InvalidOperationException("A converted property requires worker validation.");
                            }
                            continue;
                        }
                        if (candidate is null)
                        {
                            state = PrepareDetachedAssignment(target, assignment, state, assets);
                        }
                        continue;
                    }
                    SerializedProperty property = ResolveEditableProperty(target, assignment.property);
                    object? value = ReadAssignment(target, assignment, property.propertyType);
                    ValidateAssignedValue(target, property, value);
                    prepared.Add((target, property, value, assignment.componentName));
                }
                if (state is not null) elements.Add((target, state, candidate?.assetTypes));
            }

            string historyName = assignments.Count == 1 ? "Change " + assignments[0].property : "Change Properties";
            using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(historyName);
            bool changed = false;
            foreach ((EngineObject target, SerializedProperty property, object? proposed, string? component) in prepared)
            {
                cancellationToken.ThrowIfCancellationRequested();
                object? value = proposed;
                if (component is not null)
                {
                    // A previous setter in this transaction may have changed a different axis.
                    ArgumentNullException.ThrowIfNull(proposed);
                    Type type = Nullable.GetUnderlyingType(property.propertyType) ?? property.propertyType;
                    object current = property.GetValue() ?? Activator.CreateInstance(type)!;
                    value = CopyComponent(proposed, current, component);
                    ValidateAssignedValue(target, property, value);
                }
                changed |= ChangeProperty(target, property.name, () => property.SetValue(value), historyName, mergeKey);
            }
            foreach ((EngineObject target, byte[] state, var assetTypes) in elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                changed |= ApplySerializedProperties(target, GetElementType(target), state, assetTypes);
            }
            transaction.Commit();
            return new(changed ? SceneEditStatus.Applied : SceneEditStatus.NoChange);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Canceled();
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        {
            return new(SceneEditStatus.Rejected, exception.Message);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TargetInvocationException)
        {
            return new(SceneEditStatus.Fault, exception.InnerException?.Message ?? exception.Message);
        }
    }

    private byte[] PrepareDetachedAssignment(
        EngineObject target,
        ScenePropertyAssignment assignment,
        byte[]? state,
        IAssetReferenceResolver assets
    ) {
        Type type = ResolveDetachedType(target, assignment.property, out InspectionPropertyState inspection);
        object? proposed = ReadAssignment(target, assignment, type);
        if (!inspection.AllowsValue(proposed))
        {
            throw new ArgumentException($"The proposed value for '{assignment.property}' is outside its inspection range.");
        }
        state ??= target is MissingGameBehavior component
                  ? component.CaptureSerializedState()
                  : ((MissingGameSystem)target).CaptureSerializedState();
        if (assignment.componentName is { } axis)
        {
            ArgumentNullException.ThrowIfNull(proposed);
            IReadOnlyDictionary<string, object?> values = m_scenePropertySerialization.ReadDetachedProperties(
                target,
                state,
                new Dictionary<string, Type> { [assignment.property] = type },
                m_workspace.serialization,
                assets
            );
            object current = values.GetValueOrDefault(assignment.property) ?? Activator.CreateInstance(type)!;
            proposed = CopyComponent(proposed, current, axis);
        }
        return m_scenePropertySerialization.ReplaceDetachedProperty(
            target,
            state,
            assignment.property,
            type,
            proposed,
            m_workspace.serialization,
            assets
        );
    }

    private Type ResolveDetachedType(
        EngineObject target,
        string property,
        out InspectionPropertyState inspection
    ) {
        if (!CanEditLocal(target))
        {
            throw new InvalidOperationException("The current script target cannot be edited.");
        }
        return m_queries.ResolveDetachedProperty(target, property, out inspection);
    }

    private object? ReadAssignment(
        EngineObject target,
        ScenePropertyAssignment assignment,
        Type type
    ) => m_editorValueCodec.ReadJson(
        assignment.json!,
        type,
        m_workspace.serialization,
        new ScenePropertyReferences(ResolveOwnerScene(target), m_workspace, m_interactions)
    );

    private SerializedProperty ResolveEditableProperty(
        EngineObject target,
        string propertyName
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        if (m_workspace.playHierarchy is not null || !CanEditLocal(target) || target is not ISerializable serializable)
        {
            throw new InvalidOperationException("The target does not belong to an editable serialized scene.");
        }
        SerializedProperty property = m_workspace.serialization.GetProperties(serializable)
            .SingleOrDefault(candidate => string.Equals(candidate.name, propertyName, StringComparison.Ordinal))
            ?? throw new ArgumentException($"Property '{propertyName}' is not declared by this target.", nameof(propertyName));
        bool readOnly = !property.canWrite
                        || (property.visibility & PropertyVisibility.Serialize) == 0
                        || (property.visibility & PropertyVisibility.Deserialize) == 0;
        if (readOnly || m_inspectionMetadata.DescribeDeclaration(target.GetType(), propertyName).isReadOnly)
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
        InspectionPropertyState state = m_inspectionMetadata.DescribeDeclaration(target.GetType(), property.name);
        if (!state.AllowsValue(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"Value is outside the declared range of '{property.name}'.");
        }
    }

    private static string PropertyContract(Type type) => $"{type.Assembly.GetName().Name}/{type.FullName}";
}
