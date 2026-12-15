using System;
using System.Buffers.Text;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using Inno.Scripting.Execution;

using ValueKind = Inno.Editor.Interactions.EditorActionValueKind;

namespace Inno.Editor.Scene;

internal sealed record PlaySceneHistoryData(
    Guid sessionID,
    long generation,
    Guid? valueTargetID,
    ImmutableArray<PlaySceneHistoryData.PlacementChange> placements,
    ImmutableArray<PlaySceneHistoryData.PropertyChange> properties,
    ScriptExecutionAnimationParameterChange? animationParameter,
    ScriptExecutionSceneEnabledChange? enabled,
    PlaySceneHistoryData.SubtreeChange? subtreeChange,
    PlaySceneHistoryData.ElementChange? elementChange,
    ImmutableArray<PlaySceneHistoryData.MetadataChange> metadata
) {
    internal byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this, PlaySceneHistoryJsonContext.Default.PlaySceneHistoryData);

    internal static PlaySceneHistoryData Capture(
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneTarget? valueTarget,
        ScriptExecutionSceneEditReceipt receipt,
        ImmutableDictionary<(Guid persistentID, string name), PropertyBinding> bindings
    ) => new(
        identity.sessionID,
        identity.generation,
        valueTarget?.persistentID,
        receipt.placements.Select(static change => new PlacementChange(
            change.target.persistentID,
            Placement.Capture(change.before),
            Placement.Capture(change.after)
        )).ToImmutableArray(),
        receipt.properties.IsDefaultOrEmpty
        ? []
        : receipt.properties.Select(entry => new PropertyChange(
            entry.target.persistentID,
            entry.change,
            bindings.GetValueOrDefault((entry.target.persistentID, entry.change.name))
        )).ToImmutableArray(),
        receipt.animationParameter,
        receipt.enabled,
        receipt.subtreeChange is { } change
        ? new SubtreeChange(change.subtree, change.placements.Select(Placement.Capture).ToImmutableArray(), change.existsAfter)
        : null,
        receipt.elementChange is { } element
        ? new ElementChange(element.scene.persistentID, element.owner.persistentID, element.element, element.existsAfter)
        : null,
        receipt.metadata.IsDefaultOrEmpty
        ? []
        : receipt.metadata.Select(static entry => new MetadataChange(entry.target.persistentID, entry.change)).ToImmutableArray()
    );

    internal static PlaySceneHistoryData Decode(byte[] bytes)
    {
        PlaySceneHistoryData? data = JsonSerializer.Deserialize(bytes, PlaySceneHistoryJsonContext.Default.PlaySceneHistoryData);
        if (data is null || data.sessionID == Guid.Empty || data.generation <= 0
            || data.valueTargetID is { } valueTarget && valueTarget == Guid.Empty
            || data.placements.IsDefault || data.placements.Length > ScriptExecutionSceneEdit.TARGET_LIMIT
            || data.properties.IsDefault || data.properties.Length > ScriptExecutionSceneEdit.PROPERTY_LIMIT
            || data.metadata.IsDefault || data.metadata.Length > ScriptExecutionSceneEdit.TARGET_LIMIT
            || (!data.metadata.IsEmpty
                ? data.elementChange is not null || data.subtreeChange is not null || data.valueTargetID.HasValue
                  || !data.placements.IsEmpty || !data.properties.IsEmpty || data.CountValueChanges() != 0
                  || !data.metadata.All(static entry => entry.isValid)
                  || data.metadata.Select(static entry => entry.targetID).Distinct().Count() != data.metadata.Length
                : data.elementChange is { } element
                  ? data.subtreeChange is not null || data.valueTargetID.HasValue
                    || !data.placements.IsEmpty || !data.properties.IsEmpty || data.CountValueChanges() != 0
                    || !element.isValid
                  : data.subtreeChange is { } change
                    ? data.valueTargetID.HasValue
                      || !data.placements.IsEmpty || !data.properties.IsEmpty || data.CountValueChanges() != 0
                      || !change.isValid
                    : !data.properties.IsEmpty
                      ? data.valueTargetID.HasValue || !data.placements.IsEmpty || data.CountValueChanges() != 0
                        || data.properties.Any(static entry => !entry.isValid)
                      : data.valueTargetID.HasValue
                        ? data.CountValueChanges() != 1 || !data.placements.IsEmpty
                        : data.placements.IsEmpty || data.CountValueChanges() != 0 || data.placements.Any(static item => !item.isValid))
        ) {
            throw new JsonException("Invalid Play scene history payload.");
        }
        return data;
    }

    private int CountValueChanges() => (animationParameter is null ? 0 : 1) + (enabled.HasValue ? 1 : 0);

    internal readonly record struct PropertyChange(
        Guid targetID,
        ScriptExecutionPropertyChange change,
        PropertyBinding? binding
    ) {
        internal bool isValid => targetID != Guid.Empty && change is not null && (binding is null || binding.isValid);
    }

    internal sealed record PropertyBinding(
        Guid sceneID,
        Guid? parentID,
        SceneObjectKind kind,
        Guid typeID,
        int? index
    ) {
        internal bool isValid
            => sceneID != Guid.Empty && (parentID is null || parentID != Guid.Empty) && typeID != Guid.Empty && Enum.IsDefined(kind)
               && index is null or >= 0;

        internal bool MatchesOwner(SceneObjectSnapshot target)
            => !target.isMissing && target.scene.persistentID == sceneID && target.parent?.persistentID == parentID
               && target.kind == kind && target.typeID == typeID && (target.siblingIndex ?? target.collectionIndex) == index;

        internal static PropertyBinding? Capture(
            SceneObjectSnapshot target,
            ScenePropertySnapshot property
        ) {
            if (!IsPortable(property))
            {
                return null;
            }
            return new PropertyBinding(
                target.scene.persistentID,
                target.parent?.persistentID,
                target.kind,
                target.typeID,
                target.siblingIndex ?? target.collectionIndex
            );
        }

        internal static bool IsPortable(ScenePropertySnapshot property)
            => property.contracts.Count switch
        {
            1 => IsScalar(property.contracts[0].kind),
            2 => property.contracts[0].kind == ValueKind.Nullable
                 && property.contracts[0].elementContract == property.contracts[1].contract
                 && IsScalar(property.contracts[1].kind),
            _ => false
        };

        private static bool IsScalar(ValueKind kind)
            => kind is ValueKind.Boolean or ValueKind.Integer or ValueKind.Number or ValueKind.Text or ValueKind.Guid;
    }

    internal readonly record struct MetadataChange(
        Guid targetID,
        ScriptExecutionSceneMetadataChange change
    ) {
        internal bool isValid
            => targetID != Guid.Empty && change.isValid
               && (change.beforeTag != change.afterTag || change.beforeLayer != change.afterLayer
                   || change.beforeName != change.afterName);
    }

    internal sealed record ElementChange(
        Guid sceneID,
        Guid ownerID,
        ScriptExecutionSceneElementEdit edit,
        bool existsAfter
    ) {
        internal bool isValid
            => sceneID != Guid.Empty && ownerID != Guid.Empty
               && edit is { replay: { } replay, typeID: var typeID, index: >= 0 }
               && typeID != Guid.Empty && Enum.IsDefined(edit.kind)
               && (edit.kind == ScriptExecutionSceneElementKind.System) == (sceneID == ownerID)
               && replay.persistentID != Guid.Empty && replay.persistentID != sceneID && replay.persistentID != ownerID
               && replay.content is { Length: > 0 and <= ScriptExecutionSceneElementReplay.CONTENT_LIMIT }
               && Base64Url.IsValid(replay.content) && replay.proof is { Length: 43 } && Base64Url.IsValid(replay.proof);
    }

    internal sealed record SubtreeChange(
        ScriptExecutionSubtree subtree,
        ImmutableArray<Placement> placements,
        bool existsAfter
    ) {
        internal bool isValid
            => !placements.IsDefaultOrEmpty && placements.Length <= ScriptExecutionSceneEdit.TARGET_LIMIT
               && placements.All(placement => placement.isValid && placement.sceneID == placements[0].sceneID)
               && placements.Distinct().Count() == placements.Length
               && subtree is { rootIDs: var roots, content: { } content, proof: { } proof }
               && !roots.IsDefault && roots.Length == placements.Length
               && !roots.Contains(Guid.Empty) && roots.Distinct().Count() == roots.Length
               && content.Length is > 0 and <= ScriptExecutionSubtree.CONTENT_LIMIT
               && Base64Url.IsValid(content) && proof.Length == 43 && Base64Url.IsValid(proof);
    }

    internal readonly record struct Placement(
        Guid sceneID,
        Guid? parentID,
        int index
    ) {
        internal bool isValid => sceneID != Guid.Empty && (parentID is not { } parent || parent != Guid.Empty) && index >= 0;

        internal static Placement Capture(ScriptExecutionScenePlacement placement)
            => new(placement.scene.persistentID, placement.parent?.persistentID, placement.index);
    }

    internal readonly record struct PlacementChange(
        Guid targetID,
        Placement before,
        Placement after
    ) {
        internal bool isValid => targetID != Guid.Empty && before.isValid && after.isValid;
    }
}
