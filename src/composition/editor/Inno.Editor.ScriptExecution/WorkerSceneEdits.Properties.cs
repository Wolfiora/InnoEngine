using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Inno.Core.Execution;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed partial class WorkerSceneEdits
{
    private readonly InspectionMetadata m_inspectionMetadata = new();

    internal ScriptExecutionInspection? CaptureInspection(ScriptExecutionSceneTarget address)
    {
        using IDisposable scope = owner.EnterExecutionScope();
        using SerializationGeneration generation = serialization.CaptureGeneration();
        if (Resolve<EngineObject>(address) is not EngineObject target || target is not ISerializable serializable)
        {
            return null;
        }

        ImmutableArray<ScriptExecutionProperty>.Builder rows = ImmutableArray.CreateBuilder<ScriptExecutionProperty>();
        foreach (SerializedProperty property in serialization.GetProperties(serializable))
        {
            if (!property.canRead)
            {
                continue;
            }
            if (rows.Count == ScriptExecutionInspection.PROPERTY_LIMIT)
            {
                return null;
            }
            rows.Add(Capture(property));
        }
        if (target is GameObject gameObject && rows.Count < ScriptExecutionInspection.PROPERTY_LIMIT
            && CaptureAnimation(gameObject) is { } animation
        ) {
            rows.Add(animation);
        }
        return new(identity, address, rows.ToImmutable());

        ScriptExecutionProperty Capture(SerializedProperty property)
        {
            try
            {
                InspectionPropertyState state = m_inspectionMetadata.Describe(target, property.name);
                ImmutableArray<ScriptExecutionPropertyContract> contracts = valueCodec.Describe(property.propertyType, serialization)
                    .Select(ToWireContract)
                    .ToImmutableArray();
                string value = valueCodec.WriteJson(property.GetValue(), property.propertyType, serialization);
                return new(
                    state.name,
                    state.label,
                    state.tooltip,
                    state.isVisible && property.visibility != PropertyVisibility.RuntimeGet,
                    state.minimum,
                    state.maximum,
                    state.conditionMembers.ToImmutableArray(),
                    contracts,
                    value,
                    string.Empty,
                    ReadOnlyReason(target, property, state, value)
                ) { requiresPause = !m_inspectionMetadata.IsPlayEditable(target.GetType(), property.name) };
            }
            catch (Exception failure) when (CanRejectProperty(failure))
            {
                return new(property.name, property.name, string.Empty, true, null, null, [], [], null, failure.Message, failure.Message);
            }
        }
    }

    internal void PreviewProperties(
        ReadOnlySpan<byte> payload,
        Action present
    ) {
        ScriptExecutionSceneEdit edit = ScriptExecutionSceneEdit.Decode(payload);
        if (edit.operation != ScriptExecutionSceneEditOperation.SetProperties || !edit.revisions.IsEmpty)
        {
            throw new System.IO.InvalidDataException("A preview requires property replacements only.");
        }
        using IDisposable scope = owner.EnterExecutionScope();
        ScriptExecutionSceneEditReceipt result = SetProperties(edit, present);
        if (result.state == ScriptExecutionSceneEditState.OutcomeUnknown)
        {
            throw new InvalidOperationException("The worker could not restore the paused property preview.");
        }
        if (result.state != ScriptExecutionSceneEditState.Applied)
        {
            present();
        }
    }

    private ScriptExecutionSceneEditReceipt SetProperties(
        ScriptExecutionSceneEdit edit,
        Action? preview = null,
        bool running = false
    ) {
        SceneWorld world = owner.scenes;
        GameScene? activeScene = world.activeScene;
        (GameScene scene, ulong presentationRevision)[]? sceneRevisions = world.loadedScenes
            .Select(static scene => (scene, scene.presentationRevision))
            .ToArray();
        GameScene? expectedScene = null;
        if (edit.revisions is [ScriptExecutionSceneRevision expectation])
        {
            expectedScene = Resolve<GameScene>(expectation.scene);
            if (expectedScene is null)
            {
                return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
            }
            if (expectedScene.hierarchyRevision != expectation.revision)
            {
                return Reply(ScriptExecutionSceneEditState.Conflict);
            }
        }

        using SerializationGeneration generation = serialization.CaptureGeneration();
        var prepared = new List<PreparedProperty>(edit.properties.Length);
        try
        {
            foreach (ScriptExecutionScenePropertyEdit entry in edit.properties)
            {
                if (Resolve<EngineObject>(entry.target) is not EngineObject target || target is not ISerializable serializable)
                {
                    return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
                }
                if (expectedScene is not null && (target is not Transform transform || transform.gameObject.scene != expectedScene))
                {
                    return Reply(ScriptExecutionSceneEditState.Conflict);
                }
                ScriptExecutionPropertyChange change = entry.change;
                SerializedProperty? property = serialization.GetProperties(serializable).SingleOrDefault(item => item.name == change.name);
                if (property is not { canRead: true, canWrite: true })
                {
                    return Reply(ScriptExecutionSceneEditState.Rejected);
                }
                InspectionPropertyState state = m_inspectionMetadata.DescribeDeclaration(target.GetType(), property.name);
                string before = Read(property);
                if (ReadOnlyReason(target, property, state, before).Length != 0
                    || running && !m_inspectionMetadata.IsPlayEditable(target.GetType(), property.name)
                ) {
                    return Reply(ScriptExecutionSceneEditState.Rejected);
                }
                if (valueCodec.Describe(property.propertyType, serialization).FirstOrDefault()?.contract != change.contract
                    || before != change.expectedJson
                ) {
                    return Reply(ScriptExecutionSceneEditState.Conflict);
                }
                object? replacement = valueCodec.ReadJson(change.json, property.propertyType, serialization);
                if (!state.AllowsValue(replacement) || !IsValidTransformValue(target, replacement))
                {
                    return Reply(ScriptExecutionSceneEditState.Rejected);
                }
                prepared.Add(
                    new PreparedProperty(
                        entry,
                        target,
                        property,
                        valueCodec.ReadJson(before, property.propertyType, serialization),
                        replacement,
                        valueCodec.WriteJson(replacement, property.propertyType, serialization) != before
                    )
                );
            }
        }
        catch (Exception failure) when (CanRejectProperty(failure))
        {
            return Reply(ScriptExecutionSceneEditState.Rejected);
        }

        try
        {
            if (!SceneIsUnchanged())
            {
                return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
            }
            foreach (PreparedProperty item in prepared)
            {
                if (!item.changed)
                {
                    continue;
                }
                InspectionPropertyState state = m_inspectionMetadata.DescribeDeclaration(item.target.GetType(), item.property.name);
                string current = Read(item.property);
                if (!ReferenceEquals(Resolve<EngineObject>(item.entry.target), item.target)
                    || current != item.entry.change.expectedJson || ReadOnlyReason(item.target, item.property, state, current).Length != 0
                    || !state.AllowsValue(item.replacement)
                ) {
                    return RollBack(ScriptExecutionSceneEditState.Conflict);
                }
                if (!SceneIsUnchanged())
                {
                    return RollBack(ScriptExecutionSceneEditState.OutcomeUnknown);
                }
                item.property.SetValue(item.replacement);
                if (!SceneIsUnchanged())
                {
                    return RollBack(ScriptExecutionSceneEditState.OutcomeUnknown);
                }
            }
            ImmutableArray<ScriptExecutionScenePropertyEdit>.Builder changes = ImmutableArray
                .CreateBuilder<ScriptExecutionScenePropertyEdit>();
            foreach (PreparedProperty item in prepared)
            {
                string after = Read(item.property);
                if (!ReferenceEquals(Resolve<EngineObject>(item.entry.target), item.target))
                {
                    return RollBack(ScriptExecutionSceneEditState.Fault);
                }
                if (edit.requireExactProperties && after != item.entry.change.json)
                {
                    return RollBack(ScriptExecutionSceneEditState.Conflict);
                }
                if (after == item.entry.change.expectedJson)
                {
                    continue;
                }
                if (after.Length > ScriptExecutionPropertyChange.VALUE_LIMIT)
                {
                    return RollBack(ScriptExecutionSceneEditState.Fault);
                }
                changes.Add(item.entry with { change = item.entry.change with { json = after } });
            }
            if (!SceneIsUnchanged())
            {
                return RollBack(ScriptExecutionSceneEditState.OutcomeUnknown);
            }
            if (changes.Count == 0)
            {
                return Reply(ScriptExecutionSceneEditState.NoChange);
            }
            if (preview is null)
            {
                var receipt = new ScriptExecutionSceneEditReceipt(
                    edit.requestID,
                    ScriptExecutionSceneEditState.Applied,
                    [],
                    properties: changes.ToImmutable()
                );
                // Swapping the before and after values does not change the encoded length.
                ScriptExecutionSceneEdit replay = edit with
                {
                    sequence = long.MaxValue,
                    properties = receipt.properties,
                    requireExactProperties = true
                };
                return receipt.Encode().Length <= ScriptExecutionFrame.SCENE_EDIT_BYTES_LIMIT
                       && replay.Encode().Length <= ScriptExecutionFrame.SCENE_EDIT_BYTES_LIMIT
                       ? receipt
                       : RollBack(ScriptExecutionSceneEditState.Fault);
            }
        }
        catch (Exception failure) when (CanRejectProperty(failure))
        {
            return RollBack(ScriptExecutionSceneEditState.Fault);
        }

        // No inspection, checkpoint or simulation step can interleave with a paused presentation.
        ScriptExecutionSceneEditReceipt restored;
        try
        {
            preview();
        }
        finally
        {
            restored = RollBack(ScriptExecutionSceneEditState.Applied);
        }
        return restored;

        ScriptExecutionSceneEditReceipt RollBack(ScriptExecutionSceneEditState state)
        {
            for (int index = prepared.Count - 1; index >= 0; index--)
            {
                PreparedProperty item = prepared[index];
                try
                {
                    if (!ReferenceEquals(Resolve<EngineObject>(item.entry.target), item.target))
                    {
                        state = ScriptExecutionSceneEditState.OutcomeUnknown;
                    }
                    else if (Read(item.property) != item.entry.change.expectedJson)
                    {
                        item.property.SetValue(item.original);
                    }
                }
                catch (Exception failure) when (CanRejectProperty(failure))
                {
                    state = ScriptExecutionSceneEditState.OutcomeUnknown;
                }
            }
            try
            {
                if (prepared.Any(item => (
                    !ReferenceEquals(Resolve<EngineObject>(item.entry.target), item.target)
                    || Read(item.property) != item.entry.change.expectedJson
                ))
                ) {
                    state = ScriptExecutionSceneEditState.OutcomeUnknown;
                }
            }
            catch (Exception failure) when (CanRejectProperty(failure))
            {
                state = ScriptExecutionSceneEditState.OutcomeUnknown;
            }
            return Reply(state);
        }

        string Read(SerializedProperty property) => valueCodec.WriteJson(property.GetValue(), property.propertyType, serialization);

        ScriptExecutionSceneEditReceipt Reply(ScriptExecutionSceneEditState state)
            => new(edit.requestID, SceneIsUnchanged() ? state : ScriptExecutionSceneEditState.OutcomeUnknown, []);

        // Property compensation cannot restore the scene set or changes outside the submitted properties.
        bool SceneIsUnchanged()
        {
            IReadOnlyList<GameScene> loaded = world.loadedScenes;
            if (!ReferenceEquals(activeScene, world.activeScene) || loaded.Count != sceneRevisions.Length)
            {
                return false;
            }
            for (int index = 0; index < loaded.Count; index++)
            {
                (GameScene scene, ulong revision) = sceneRevisions[index];
                if (!ReferenceEquals(loaded[index], scene) || scene.presentationRevision != revision)
                {
                    return false;
                }
            }
            return true;
        }
    }

    private string ReadOnlyReason(
        EngineObject target,
        SerializedProperty property,
        InspectionPropertyState state,
        string value
    ) {
        const PropertyVisibility REQUIRED = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
        if (state.isReadOnly || !property.canWrite || (property.visibility & REQUIRED) != REQUIRED)
        {
            return "The current property declaration does not allow this edit.";
        }
        bool transformChannel = target is Transform
                                && property.name is nameof(Transform.localPosition)
                                   or nameof(Transform.localRotation) or nameof(Transform.localScale);
        if (!transformChannel && !m_inspectionMetadata.IsPlayEditable(target.GetType(), property.name))
        {
            return "The property is not marked PlayEditable.";
        }
        return value.Length <= ScriptExecutionPropertyChange.VALUE_LIMIT
               ? string.Empty
               : "The property value exceeds the Play edit limit.";
    }

    private static bool IsValidTransformValue(
        EngineObject target,
        object? value
    ) => target is not Transform || value switch
    {
        Vector3 number => float.IsFinite(number.x) && float.IsFinite(number.y) && float.IsFinite(number.z),
        Quaternion rotation => IsUsableRotation(rotation),
        _ => false
    };

    private static bool IsUsableRotation(Quaternion rotation)
    {
        float squaredLength = rotation.LengthSquared();
        return float.IsFinite(squaredLength) && squaredLength > 0;
    }

    private static bool CanRejectProperty(Exception failure)
        => failure is not OutOfMemoryException and not StackOverflowException and not AccessViolationException
           and not OperationCanceledException && RetirementPendingException.Find(failure) is null;

    private static ScriptExecutionPropertyContract ToWireContract(EditorActionValueContract contract)
        => new(
            contract.contract,
            contract.kind.ToString(),
            contract.elementContract,
            contract.keyContract,
            contract.members.Select(static member => new ScriptExecutionPropertyMember(
                member.name,
                member.contract,
                member.canEncode,
                member.canDecode
            )).ToImmutableArray(),
            contract.names.ToImmutableArray(),
            contract.reason
        );

    private sealed record PreparedProperty(
        ScriptExecutionScenePropertyEdit entry,
        EngineObject target,
        SerializedProperty property,
        object? original,
        object? replacement,
        bool changed
    );
}
