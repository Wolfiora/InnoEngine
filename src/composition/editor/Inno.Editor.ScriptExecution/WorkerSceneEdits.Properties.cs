using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Inno.Assets;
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
    private readonly Dictionary<Type, InspectionDescriptor[]> m_inspectionDescriptors = [];

    internal ScriptExecutionInspection? CaptureInspection(ScriptExecutionSceneTarget address)
    {
        using IDisposable scope = owner.EnterExecutionScope();
        using SerializationGeneration generation = serialization.CaptureGeneration();
        if (Resolve<EngineObject>(address) is not EngineObject target || target is not ISerializable)
        {
            return null;
        }

        Type type = target.GetType();
        if (!m_inspectionDescriptors.TryGetValue(type, out InspectionDescriptor[]? descriptors))
        {
            descriptors = serialization.GetMetadata(type).members
                .Where(static member => (member.visibility & PropertyVisibility.RuntimeGet) != 0)
                .Select(member => DescribeInspection(type, member))
                .ToArray();
            m_inspectionDescriptors.Add(type, descriptors);
        }
        if (descriptors.Length > ScriptExecutionInspection.PROPERTY_LIMIT)
        {
            return null;
        }
        var references = new WorkerAssetReferences(owner, types);
        ImmutableArray<ScriptExecutionProperty>.Builder rows = ImmutableArray.CreateBuilder<ScriptExecutionProperty>();
        foreach (InspectionDescriptor descriptor in descriptors)
        {
            rows.Add(Capture(descriptor));
        }
        if (target is GameObject gameObject && rows.Count < ScriptExecutionInspection.PROPERTY_LIMIT
            && CaptureAnimation(gameObject) is { } animation
        ) {
            rows.Add(animation);
        }
        return new(identity, address, rows.ToImmutable());

        ScriptExecutionProperty Capture(InspectionDescriptor descriptor)
        {
            SerializationMemberMetadata member = descriptor.member;
            if (descriptor.error is { } error)
            {
                return UnavailableInspection(member.name, error);
            }
            try
            {
                InspectionPropertyState state = descriptor.state!;
                if (descriptor.conditions.Length != 0)
                {
                    state = m_inspectionMetadata.Describe(target, member.name);
                }
                int transientCount = references.transientCount;
                string value = valueCodec.CaptureJson(member.GetValue(target), member.type, serialization, references, out var contracts);
                return new(
                    state.name,
                    state.label,
                    state.tooltip,
                    state.isVisible && member.visibility != PropertyVisibility.RuntimeGet,
                    state.minimum,
                    state.maximum,
                    descriptor.conditions,
                    contracts is null ? descriptor.contracts : contracts.Select(ToWireContract).ToImmutableArray(),
                    value,
                    string.Empty,
                    references.transientCount != transientCount
                    ? "Runtime-only assets cannot be restored by Play history."
                    : ReadOnlyReason(type, member.name, member.visibility, state, value, descriptor.playEditable)
                ) { requiresPause = !descriptor.playEditable };
            }
            catch (Exception failure) when (CanRejectProperty(failure))
            {
                return UnavailableInspection(member.name, failure.Message);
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

    internal static ScriptExecutionPropertyContract ToWireContract(EditorActionValueContract contract)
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

    private InspectionDescriptor DescribeInspection(
        Type type,
        SerializationMemberMetadata member
    ) {
        try
        {
            InspectionPropertyState state = m_inspectionMetadata.DescribeDeclaration(type, member.name);
            return new(
                member,
                state,
                state.conditionMembers.ToImmutableArray(),
                valueCodec.Describe(member.type, serialization).Select(ToWireContract).ToImmutableArray(),
                m_inspectionMetadata.IsPlayEditable(type, member.name),
                null
            );
        }
        catch (Exception failure) when (CanRejectProperty(failure))
        {
            return new(member, null, [], [], false, failure.Message);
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
        using var leases = new LifetimeScope();
        var references = new WorkerAssetReferences(owner, types, leases);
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
                if (references.transientCount != 0 || ReadOnlyReason(target, property, state, before).Length != 0
                    || running && !m_inspectionMetadata.IsPlayEditable(target.GetType(), property.name)
                ) {
                    return Reply(ScriptExecutionSceneEditState.Rejected);
                }
                if (valueCodec.Describe(property.propertyType, serialization).FirstOrDefault()?.contract != change.contract
                    || before != change.expectedJson
                ) {
                    return Reply(ScriptExecutionSceneEditState.Conflict);
                }
                object? replacement = valueCodec.ReadJson(change.json, property.propertyType, serialization, references);
                if (!state.AllowsValue(replacement) || !IsValidTransformValue(target, replacement))
                {
                    return Reply(ScriptExecutionSceneEditState.Rejected);
                }
                prepared.Add(
                    new PreparedProperty(
                        entry,
                        target,
                        property,
                        valueCodec.ReadJson(before, property.propertyType, serialization, references),
                        replacement,
                        valueCodec.WriteJson(replacement, property.propertyType, serialization, references) != before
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
            var appliedAssets = new HashSet<Guid>();
            var result = new WorkerAssetReferences(owner, types) { observed = [] };
            foreach (PreparedProperty item in prepared)
            {
                result.observed.Clear();
                string after = valueCodec.WriteJson(item.property.GetValue(), item.property.propertyType, serialization, result);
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
                if (result.transientCount != 0 || after.Length > ScriptExecutionPropertyChange.VALUE_LIMIT)
                {
                    return RollBack(ScriptExecutionSceneEditState.Fault);
                }
                appliedAssets.UnionWith(result.observed);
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
                if (receipt.Encode().Length > ScriptExecutionFrame.SCENE_EDIT_BYTES_LIMIT
                    || replay.Encode().Length > ScriptExecutionFrame.SCENE_EDIT_BYTES_LIMIT
                ) {
                    return RollBack(ScriptExecutionSceneEditState.Fault);
                }
                // Only committed property values outlive the edit leases.
                foreach (Guid id in appliedAssets)
                {
                    _ = owner.assets.Load<AssetObject>(id);
                }
                return receipt;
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

        string Read(SerializedProperty property)
            => valueCodec.WriteJson(property.GetValue(), property.propertyType, serialization, references);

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
    ) => ReadOnlyReason(
        target.GetType(),
        property.name,
        property.visibility,
        state,
        value,
        m_inspectionMetadata.IsPlayEditable(target.GetType(), property.name)
    );

    private static string ReadOnlyReason(
        Type type,
        string name,
        PropertyVisibility visibility,
        InspectionPropertyState state,
        string value,
        bool playEditable
    ) {
        const PropertyVisibility REQUIRED = PropertyVisibility.Serialize | PropertyVisibility.Deserialize | PropertyVisibility.RuntimeSet;
        if (state.isReadOnly || (visibility & REQUIRED) != REQUIRED)
        {
            return "The current property declaration does not allow this edit.";
        }
        bool transformChannel = typeof(Transform).IsAssignableFrom(type)
                                && name is nameof(Transform.localPosition)
                                   or nameof(Transform.localRotation) or nameof(Transform.localScale);
        if (!transformChannel && !playEditable)
        {
            return "The property is not marked PlayEditable.";
        }
        return value.Length <= ScriptExecutionPropertyChange.VALUE_LIMIT
               ? string.Empty
               : "The property value exceeds the Play edit limit.";
    }

    private static ScriptExecutionProperty UnavailableInspection(
        string name,
        string error
    ) => new(name, name, string.Empty, true, null, null, [], [], null, error, error);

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

    private sealed record InspectionDescriptor(
        SerializationMemberMetadata member,
        InspectionPropertyState? state,
        ImmutableArray<string> conditions,
        ImmutableArray<ScriptExecutionPropertyContract> contracts,
        bool playEditable,
        string? error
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
