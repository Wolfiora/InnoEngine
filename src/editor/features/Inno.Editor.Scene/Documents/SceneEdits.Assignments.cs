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
        CancellationToken cancellationToken
    ) {
        try
        {
            using EditorHistoryTransaction? transaction = assignments.Count > 1
                                                          ? m_interactions.history.BeginTransaction("Change Properties")
                                                          : null;
            bool changed = false;
            foreach (ScenePropertyAssignment assignment in assignments)
            {
                if (assignment.expectedJson is { } expected)
                {
                    foreach (EngineObject target in targets)
                    {
                        if (!m_queries.GetProperties(EditorObjectReference.Capture(target), count: 1000)
                            .Any(row => row.inspection.name == assignment.property && row.json == expected)
                        ) {
                            return new(SceneEditStatus.Conflict, "The captured property value has changed.");
                        }
                    }
                }
                changed |= ApplyPropertyAssignment(targets, assignment, mergeKey, cancellationToken);
            }
            transaction?.Commit();
            if (changed && mergeKey is not null)
            {
                foreach (EngineObject target in targets)
                {
                    if (target is MissingGameBehavior or MissingGameSystem)
                    {
                        m_queries.RefreshGestureConditions(target, assignments);
                    }
                }
            }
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

    private bool ApplyPropertyAssignment(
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
        List<(EngineObject target, byte[] state)> elements = [];
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        IAssetReferenceResolver assets = m_workspace.pipeline.ForScope(AssetDeploymentScope.Runtime);
        foreach (EngineObject target in targets.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidatePropertyAssignment(target, assignment);
            if (target is MissingGameBehavior or MissingGameSystem)
            {
                Type type = ResolveDetachedType(target, assignment.property, out InspectionPropertyState inspection);
                object? proposed = ReadAssignment(target, assignment, type);
                if (!inspection.AllowsValue(proposed))
                {
                    throw new ArgumentException($"The proposed value for '{assignment.property}' is outside its inspection range.");
                }
                byte[] current = target is MissingGameBehavior component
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
                continue;
            }
            SerializedProperty property = ResolveEditableProperty(target, assignment.property);
            object? value = ReadAssignment(target, assignment, property.propertyType);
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
        bool changed = false;
        foreach ((EngineObject target, SerializedProperty property, object? value) in prepared)
        {
            cancellationToken.ThrowIfCancellationRequested();
            changed |= ChangeProperty(target, property.name, () => property.SetValue(value), historyName, mergeKey);
        }
        foreach ((EngineObject target, byte[] state) in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            changed |= ApplySerializedProperties(target, GetElementType(target), state);
        }
        transaction.Commit();
        return changed;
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
        if (!state.AllowsValue(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"Value is outside the declared range of '{property.name}'.");
        }
    }

    private static string PropertyContract(Type type) => $"{type.Assembly.GetName().Name}/{type.FullName}";
}
