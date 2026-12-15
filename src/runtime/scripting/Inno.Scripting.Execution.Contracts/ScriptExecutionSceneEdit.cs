using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

/// <summary>
/// A transient edit target interpreted only by the main world of the addressed worker generation.
/// </summary>
/// <param name="persistentID">
/// The scene object's durable identity, used to verify the addressed registration.
/// </param>
/// <param name="runtimeID">
/// The exact slot in the addressed world's local allocator; never a persistence value.
/// </param>
public readonly record struct ScriptExecutionSceneTarget(
    Guid persistentID,
    int runtimeID
);

/// <summary>
/// Requires a scene to retain its observed revisions until the edit takes effect.
/// </summary>
/// <param name="scene">
/// The exact scene registration.
/// </param>
/// <param name="revision">
/// The observed hierarchy revision.
/// </param>
/// <param name="elementRevision">
/// The observed collection revision, required for component and system edits.
/// </param>
public readonly record struct ScriptExecutionSceneRevision(
    ScriptExecutionSceneTarget scene,
    ulong revision,
    ulong? elementRevision = null
);

/// <summary>
/// Identifies a typed operation submitted on the scene edit channel.
/// </summary>
public enum ScriptExecutionSceneEditOperation
{
    /// <summary>
    /// Read the retained outcome without executing or repeating an edit.
    /// </summary>
    Lookup,
    /// <summary>
    /// Move the minimal selected hierarchy roots as a single operation.
    /// </summary>
    Move,
    /// <summary>
    /// Atomically replace the exact placements captured by a previous move.
    /// </summary>
    Place,
    /// <summary>
    /// Assign serialized properties with exact value preconditions and an optional Transform scene revision.
    /// </summary>
    SetProperties,
    /// <summary>
    /// Assign one parameter of an exact controller playback.
    /// </summary>
    SetAnimationParameter,
    /// <summary>
    /// Set the explicit activation flag of an object, behavior or system.
    /// </summary>
    SetEnabled,
    /// <summary>
    /// Create a GameObject at the exact scene or parent, optionally with initial built-in values.
    /// </summary>
    CreateObject,
    /// <summary>
    /// Restore one captured graph at the roots' recorded placements.
    /// </summary>
    RestoreSubtree,
    /// <summary>
    /// Remove selected subtrees when their exact registrations, placements and any replay contents match.
    /// </summary>
    RemoveSubtree,
    /// <summary>
    /// Duplicate selected subtrees in one scene at explicit placements with fresh persistent identities.
    /// </summary>
    DuplicateSubtree,
    /// <summary>
    /// Add a component or system to an exact owner.
    /// </summary>
    AddElement,
    /// <summary>
    /// Remove the exact component or system from its owner.
    /// </summary>
    RemoveElement,
    /// <summary>
    /// Restore a recorded component or system to its exact owner.
    /// </summary>
    RestoreElement,
    /// <summary>
    /// Assign built-in scene or object metadata after validating the entire exact selection.
    /// </summary>
    SetMetadata
}

/// <summary>
/// Captures an activation flag before and after a requested edit.
/// </summary>
/// <param name="before">
/// The expected or previous flag.
/// </param>
/// <param name="after">
/// The proposed or resulting flag.
/// </param>
public readonly record struct ScriptExecutionSceneEnabledChange(
    bool before,
    bool after
);

/// <summary>
/// A bounded JSON property replacement, interpreted against an exact target and declaration.
/// </summary>
/// <param name="name">
/// The serialized member name.
/// </param>
/// <param name="contract">
/// The current declared value contract.
/// </param>
/// <param name="expectedJson">
/// The latest observed value, encoded by the worker.
/// </param>
/// <param name="json">
/// The requested replacement.
/// </param>
public sealed record ScriptExecutionPropertyChange(
    string name,
    string contract,
    string expectedJson,
    string json
) {
    /// <summary>
    /// Maximum characters per editable value.
    /// </summary>
    public const int VALUE_LIMIT = 4 * 1024;

    internal bool IsValid()
        => name is { Length: > 0 and <= 512 }
           && contract is { Length: > 0 and <= 512 }
           && expectedJson is { Length: > 0 and <= VALUE_LIMIT }
           && json is { Length: > 0 and <= VALUE_LIMIT };
}

/// <summary>
/// Describes one scene mutation or result lookup. Generation admission is part of the enclosing execution message.
/// </summary>
/// <param name="requestID">
/// The immutable identity also used to request the resulting receipt.
/// </param>
/// <param name="sequence">
/// A positive, strictly increasing edit number in this generation, or zero for lookup by request identity.
/// </param>
/// <param name="operation">
/// The operation to apply.
/// </param>
/// <param name="targets">
/// The ordered targets, or an empty array for receipt lookup.
/// </param>
/// <param name="revisions">
/// The scene revisions needed by the operation.
/// </param>
/// <param name="destination">
/// The addressed scene for placement or structural changes, otherwise null.
/// </param>
/// <param name="parent">
/// The addressed parent, or null for scene roots.
/// </param>
/// <param name="index">
/// The final sibling index for a move.
/// Null means append where supported.
/// </param>
/// <param name="placements">
/// The exact roots and their expected and replacement placements.
/// </param>
/// <param name="properties">
/// The exact property replacements for a serialized assignment.
/// </param>
/// <param name="animationParameter">
/// The input change for an exact animation playback.
/// </param>
/// <param name="enabled">
/// The activation change for an exact scene member.
/// </param>
/// <param name="requireExactProperties">
/// Whether a property replay must restore the recorded results without normalization.
/// </param>
/// <param name="subtree">
/// The persistent subtree data required for exact structural replay.
/// </param>
/// <param name="subtreePlacements">
/// The final placement of each duplicate or restored root, or the expected placement for removal.
/// </param>
/// <param name="sourcePlacements">
/// The expected placement of each source root when duplicating a selection.
/// </param>
/// <param name="element">
/// An element edit; targets contain the owner first, then the removed member if applicable.
/// </param>
/// <param name="metadata">
/// The bounded set of exact scene or object metadata replacements.
/// </param>
/// <param name="creation">
/// The initial state of a newly created GameObject, or null for the defaults.
/// </param>
public sealed record ScriptExecutionSceneEdit(
    Guid requestID,
    long sequence,
    ScriptExecutionSceneEditOperation operation,
    ImmutableArray<ScriptExecutionSceneTarget> targets,
    ImmutableArray<ScriptExecutionSceneRevision> revisions,
    ScriptExecutionSceneTarget? destination = null,
    ScriptExecutionSceneTarget? parent = null,
    int? index = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ScriptExecutionScenePlacementChange> placements = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ScriptExecutionScenePropertyEdit> properties = default,
    ScriptExecutionAnimationParameterChange? animationParameter = null,
    ScriptExecutionSceneEnabledChange? enabled = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool requireExactProperties = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ScriptExecutionSubtree? subtree = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ScriptExecutionScenePlacement> subtreePlacements = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ScriptExecutionScenePlacement> sourcePlacements = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ScriptExecutionSceneElementEdit? element = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ScriptExecutionSceneMetadataEdit> metadata = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ScriptExecutionSceneObjectCreation? creation = null
) {
    /// <summary>
    /// Limits a single operation's target count so receipts always fit on the channel.
    /// </summary>
    public const int TARGET_LIMIT = 64;

    /// <summary>
    /// Limits the number of distinct property replacements in one operation.
    /// </summary>
    public const int PROPERTY_LIMIT = 64;

    /// <summary>
    /// Creates a request identity bound to its immutable generation-local number.
    /// </summary>
    /// <param name="sequence">
    /// The caller's next positive scene edit number.
    /// </param>
    /// <returns>
    /// An identity to reuse only for this request and its receipt lookup.
    /// </returns>
    public static Guid CreateRequestID(long sequence)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sequence);
        Span<byte> bytes = stackalloc byte[16];
        _ = Guid.NewGuid().TryWriteBytes(bytes);
        BinaryPrimitives.WriteInt64LittleEndian(bytes, sequence);
        return new Guid(bytes);
    }

    /// <summary>
    /// Encodes this detached request for the existing execution connection.
    /// </summary>
    /// <returns>
    /// The encoded request.
    /// </returns>
    public byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this, SceneEditJsonContext.Default.ScriptExecutionSceneEdit);

    /// <summary>
    /// Decodes a request and validates the shape and bounds of its operation.
    /// </summary>
    /// <param name="payload">
    /// The bounded execution payload.
    /// </param>
    /// <returns>
    /// The validated request.
    /// </returns>
    public static ScriptExecutionSceneEdit Decode(ReadOnlySpan<byte> payload)
    {
        ScriptExecutionSceneEdit? edit = JsonSerializer.Deserialize(payload, SceneEditJsonContext.Default.ScriptExecutionSceneEdit);
        Span<byte> requestID = stackalloc byte[16];
        if (edit is null || edit.requestID == Guid.Empty || edit.targets.IsDefault || edit.revisions.IsDefault
            || edit.targets.Length > TARGET_LIMIT || edit.revisions.Length > TARGET_LIMIT + 1
            || (edit.operation == ScriptExecutionSceneEditOperation.Lookup
                ? edit.sequence != 0
                : !edit.requestID.TryWriteBytes(requestID) || edit.sequence <= 0
                  || BinaryPrimitives.ReadInt64LittleEndian(requestID) != edit.sequence)
        ) {
            throw new InvalidDataException("Invalid scene edit envelope.");
        }
        foreach (ScriptExecutionSceneTarget target in edit.targets)
        {
            ValidateTarget(target);
        }
        bool editsElements = edit.operation is ScriptExecutionSceneEditOperation.AddElement
                             or ScriptExecutionSceneEditOperation.RemoveElement or ScriptExecutionSceneEditOperation.RestoreElement;
        foreach (ScriptExecutionSceneRevision revision in edit.revisions)
        {
            ValidateTarget(revision.scene);
            if (revision.elementRevision.HasValue != editsElements)
            {
                throw new InvalidDataException("Invalid collection revision for the scene edit operation.");
            }
        }
        if (edit.destination is { } destination)
        {
            ValidateTarget(destination);
        }
        if (edit.parent is { } parent)
        {
            ValidateTarget(parent);
        }
        if (!edit.placements.IsDefaultOrEmpty)
        {
            if (edit.operation != ScriptExecutionSceneEditOperation.Place || edit.placements.Length > TARGET_LIMIT)
            {
                throw new InvalidDataException("Invalid scene edit placements.");
            }
            foreach (ScriptExecutionScenePlacementChange change in edit.placements)
            {
                ValidateTarget(change.target);
                ValidatePlacement(change.before);
                ValidatePlacement(change.after);
            }
        }
        if ((!edit.properties.IsDefaultOrEmpty || edit.requireExactProperties)
            && edit.operation != ScriptExecutionSceneEditOperation.SetProperties
        ) {
            throw new InvalidDataException("Unexpected scene property replacement.");
        }
        if (edit.animationParameter is not null && edit.operation != ScriptExecutionSceneEditOperation.SetAnimationParameter)
        {
            throw new InvalidDataException("Unexpected animation parameter replacement.");
        }
        if (edit.enabled.HasValue && edit.operation != ScriptExecutionSceneEditOperation.SetEnabled)
        {
            throw new InvalidDataException("Unexpected scene activation replacement.");
        }
        if (!edit.metadata.IsDefaultOrEmpty && edit.operation != ScriptExecutionSceneEditOperation.SetMetadata)
        {
            throw new InvalidDataException("Unexpected scene metadata replacement.");
        }
        if (edit.creation is { } creation && (edit.operation != ScriptExecutionSceneEditOperation.CreateObject || !creation.isValid))
        {
            throw new InvalidDataException("Invalid initial scene object state.");
        }
        if (edit.subtree is not null && edit.operation is not (ScriptExecutionSceneEditOperation.RestoreSubtree
                                                               or ScriptExecutionSceneEditOperation.RemoveSubtree)
        ) {
            throw new InvalidDataException("Unexpected subtree replay.");
        }
        if (edit.element is not null && edit.operation is not (ScriptExecutionSceneEditOperation.AddElement
            or ScriptExecutionSceneEditOperation.RemoveElement or ScriptExecutionSceneEditOperation.RestoreElement)
        ) {
            throw new InvalidDataException("Unexpected scene element edit.");
        }
        if (!edit.subtreePlacements.IsDefaultOrEmpty && edit.operation is not (ScriptExecutionSceneEditOperation.RestoreSubtree
            or ScriptExecutionSceneEditOperation.RemoveSubtree or ScriptExecutionSceneEditOperation.DuplicateSubtree)
            || !edit.sourcePlacements.IsDefaultOrEmpty && edit.operation != ScriptExecutionSceneEditOperation.DuplicateSubtree
        ) {
            throw new InvalidDataException("Unexpected subtree placement.");
        }
        bool valid = edit.operation switch
        {
            ScriptExecutionSceneEditOperation.Lookup => edit.targets.IsEmpty && edit.revisions.IsEmpty
                                                        && edit.destination is null && edit.parent is null && edit.index is null,
            ScriptExecutionSceneEditOperation.Move => !edit.targets.IsEmpty && !edit.revisions.IsEmpty
                                                      && edit.destination.HasValue && edit.index is not < 0,
            ScriptExecutionSceneEditOperation.Place => edit.targets.IsEmpty && edit.revisions.IsEmpty
                                                       && edit.destination is null && edit.parent is null && edit.index is null
                                                       && !edit.placements.IsDefaultOrEmpty,
            ScriptExecutionSceneEditOperation.SetProperties => edit.targets.IsEmpty && edit.revisions.Length <= 1
                                                               && edit.destination is null && edit.parent is null && edit.index is null
                                                               && ValidProperties(edit.properties),
            ScriptExecutionSceneEditOperation.SetAnimationParameter => edit.targets.Length == 1 && edit.revisions.IsEmpty
            && edit.destination is null && edit.parent is null && edit.index is null
            && edit.animationParameter is not null && edit.animationParameter.IsValid(),
            ScriptExecutionSceneEditOperation.SetEnabled => edit.targets.Length == 1 && edit.revisions.IsEmpty
                                                            && edit.destination is null && edit.parent is null && edit.index is null
                                                            && edit.enabled.HasValue,
            ScriptExecutionSceneEditOperation.CreateObject => edit.targets.IsEmpty && HasSubtreeDestination(edit)
                                                              && edit.index is null,
            ScriptExecutionSceneEditOperation.RestoreSubtree => edit.targets.IsEmpty && edit.subtree is { isValid: true } restore
                                                                && HasSubtreeSelection(edit, restore.rootIDs.Length),
            ScriptExecutionSceneEditOperation.RemoveSubtree => HasSubtreeSelection(edit, edit.targets.Length)
            && HasDistinctTargets(edit.targets)
            && (edit.subtree is null || edit.subtree.isValid && RootsMatch(edit.subtree, edit.targets)),
            ScriptExecutionSceneEditOperation.DuplicateSubtree => HasSubtreeSelection(edit, edit.targets.Length)
            && HasDistinctTargets(edit.targets)
            && ValidSubtreePlacements(edit.sourcePlacements, edit.targets.Length, edit.destination),
            ScriptExecutionSceneEditOperation.AddElement => HasElementEdit(edit, 1) && edit.element!.replay is null,
            ScriptExecutionSceneEditOperation.RemoveElement => HasElementEdit(edit, 2) && HasDistinctTargets(edit.targets)
            && (edit.element!.replay is null || edit.element.replay.persistentID == edit.targets[1].persistentID),
            ScriptExecutionSceneEditOperation.RestoreElement => HasElementEdit(edit, 1)
            && edit.element!.replay is { } replay && replay.persistentID != edit.targets[0].persistentID,
            ScriptExecutionSceneEditOperation.SetMetadata => edit.targets.IsEmpty && edit.revisions.IsEmpty
                                                             && edit.destination is null && edit.parent is null && edit.index is null
                                                             && ValidMetadata(edit.metadata, requireChanges: false),
            _ => false
        };
        return valid ? edit : throw new InvalidDataException("Invalid scene edit operation.");
    }

    private static bool HasElementEdit(
        ScriptExecutionSceneEdit edit,
        int count
    ) => edit.element is { isValid: true } && edit.targets.Length == count && edit.revisions.Length == 1
         && edit.destination is null && edit.parent is null && edit.index is null;

    private static bool HasSubtreeDestination(ScriptExecutionSceneEdit edit)
        => edit.destination.HasValue && edit.revisions.Length == 1 && edit.revisions[0].scene == edit.destination.Value;

    private static bool HasSubtreeSelection(
        ScriptExecutionSceneEdit edit,
        int count
    ) => HasSubtreeDestination(edit) && edit.parent is null && edit.index is null
         && ValidSubtreePlacements(edit.subtreePlacements, count, edit.destination);

    internal static bool ValidSubtreePlacements(
        ImmutableArray<ScriptExecutionScenePlacement> placements,
        int count,
        ScriptExecutionSceneTarget? scene
    ) {
        if (placements.IsDefaultOrEmpty || placements.Length != count || count > TARGET_LIMIT)
        {
            return false;
        }
        var seen = new HashSet<ScriptExecutionScenePlacement>();
        foreach (ScriptExecutionScenePlacement placement in placements)
        {
            ValidatePlacement(placement);
            if (placement.scene != scene || !seen.Add(placement))
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasDistinctTargets(ImmutableArray<ScriptExecutionSceneTarget> targets)
        => targets.Select(static target => target.persistentID).Distinct().Count() == targets.Length;

    internal static bool RootsMatch(
        ScriptExecutionSubtree subtree,
        ImmutableArray<ScriptExecutionSceneTarget> targets
    ) => !targets.IsDefault && subtree.rootIDs.SequenceEqual(targets.Select(static target => target.persistentID));

    internal static void ValidatePlacement(ScriptExecutionScenePlacement placement)
    {
        ValidateTarget(placement.scene);
        if (placement.parent is { } parent)
        {
            ValidateTarget(parent);
        }
        if (placement.index < 0)
        {
            throw new InvalidDataException("Invalid scene edit placement index.");
        }
    }

    internal static void ValidateTarget(ScriptExecutionSceneTarget target)
    {
        if (target.persistentID == Guid.Empty || target.runtimeID <= 0)
        {
            throw new InvalidDataException("Invalid scene edit target.");
        }
    }

    internal static bool ValidProperties(ImmutableArray<ScriptExecutionScenePropertyEdit> properties)
    {
        if (properties.IsDefaultOrEmpty || properties.Length > PROPERTY_LIMIT)
        {
            return false;
        }
        var keys = new HashSet<(ScriptExecutionSceneTarget, string)>();
        foreach (ScriptExecutionScenePropertyEdit entry in properties)
        {
            ValidateTarget(entry.target);
            if (entry.change is null || !entry.change.IsValid() || !keys.Add((entry.target, entry.change.name)))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool ValidMetadata(
        ImmutableArray<ScriptExecutionSceneMetadataEdit> entries,
        bool requireChanges
    ) {
        if (entries.IsDefaultOrEmpty || entries.Length > TARGET_LIMIT)
        {
            return false;
        }
        var objects = new HashSet<Guid>();
        foreach (ScriptExecutionSceneMetadataEdit entry in entries)
        {
            ValidateTarget(entry.target);
            if (!entry.change.isValid || requireChanges && !entry.change.isChange || !objects.Add(entry.target.persistentID))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Describes the authoritative disposition of a Scene edit.
/// </summary>
public enum ScriptExecutionSceneEditState
{
    /// <summary>
    /// The outcome is not retained by this generation.
    /// </summary>
    OutcomeUnknown,
    /// <summary>
    /// The operation completed and changed the world.
    /// </summary>
    Applied,
    /// <summary>
    /// The request was valid but already matched the requested state.
    /// </summary>
    NoChange,
    /// <summary>
    /// The owner prohibited the operation.
    /// </summary>
    Rejected,
    /// <summary>
    /// The edit's preconditions or request identity did not match.
    /// </summary>
    Conflict,
    /// <summary>
    /// An exact object registration no longer exists.
    /// </summary>
    TargetUnavailable,
    /// <summary>
    /// The caller canceled before admission.
    /// </summary>
    Canceled,
    /// <summary>
    /// The owner reported a failure and did not acknowledge a completed edit.
    /// </summary>
    Fault
}

/// <summary>
/// An exact placement within the addressed generation.
/// </summary>
/// <param name="scene">
/// The exact containing scene.
/// </param>
/// <param name="parent">
/// The exact parent, if any.
/// </param>
/// <param name="index">
/// The object's index among its siblings.
/// </param>
public readonly record struct ScriptExecutionScenePlacement(
    ScriptExecutionSceneTarget scene,
    ScriptExecutionSceneTarget? parent,
    int index
);

/// <summary>
/// The previous and resulting placement of one moved root.
/// </summary>
/// <param name="target">
/// The exact moved object.
/// </param>
/// <param name="before">
/// The placement before the operation.
/// </param>
/// <param name="after">
/// The placement after the operation.
/// </param>
public readonly record struct ScriptExecutionScenePlacementChange(
    ScriptExecutionSceneTarget target,
    ScriptExecutionScenePlacement before,
    ScriptExecutionScenePlacement after
);

/// <summary>
/// The result from the addressed scene owner, with detached values for presentation and history.
/// </summary>
/// <param name="requestID">
/// The request whose outcome this describes.
/// </param>
/// <param name="state">
/// The authoritative disposition.
/// </param>
/// <param name="placements">
/// The roots whose placements changed.
/// </param>
/// <param name="properties">
/// The exact property owners, keys, and actual before and after values for history.
/// </param>
/// <param name="animationParameter">
/// The exact animation parameter and actual before and after values for history.
/// </param>
/// <param name="enabled">
/// The actual before and after activation flags for history.
/// </param>
/// <param name="subtreeChange">
/// The exact registration and persistent data of an inserted or removed subtree.
/// </param>
/// <param name="elementChange">
/// The exact registration and persistent data of an inserted or removed scene element.
/// </param>
/// <param name="metadata">
/// The exact scenes or objects and actual metadata changes for history.
/// </param>
public sealed record ScriptExecutionSceneEditReceipt(
    Guid requestID,
    ScriptExecutionSceneEditState state,
    ImmutableArray<ScriptExecutionScenePlacementChange> placements,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ScriptExecutionScenePropertyEdit> properties = default,
    ScriptExecutionAnimationParameterChange? animationParameter = null,
    ScriptExecutionSceneEnabledChange? enabled = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ScriptExecutionSubtreeChange? subtreeChange = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ScriptExecutionSceneElementChange? elementChange = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ScriptExecutionSceneMetadataEdit> metadata = default
) {
    /// <summary>
    /// Encodes this detached receipt for the existing execution connection.
    /// </summary>
    /// <returns>
    /// The encoded receipt.
    /// </returns>
    public byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this, SceneEditJsonContext.Default.ScriptExecutionSceneEditReceipt);

    /// <summary>
    /// Decodes the bounded receipt for a particular scene request.
    /// </summary>
    /// <param name="payload">
    /// The detached execution response.
    /// </param>
    /// <param name="request">
    /// The validated original request, or the lookup request if the mutation is not available.
    /// </param>
    /// <returns>
    /// The verified receipt.
    /// </returns>
    public static ScriptExecutionSceneEditReceipt Decode(
        ReadOnlySpan<byte> payload,
        ScriptExecutionSceneEdit request
    ) {
        ArgumentNullException.ThrowIfNull(request);
        ScriptExecutionSceneEditReceipt? receipt = JsonSerializer.Deserialize(
            payload,
            SceneEditJsonContext.Default.ScriptExecutionSceneEditReceipt
        );
        if (receipt is null || receipt.requestID != request.requestID || !Enum.IsDefined(receipt.state)
            || receipt.placements.IsDefault || receipt.placements.Length > ScriptExecutionSceneEdit.TARGET_LIMIT
            || !receipt.HasExpectedPayload()
        ) {
            throw new InvalidDataException("The scene edit receipt is invalid or addresses another request.");
        }
        if (receipt.state == ScriptExecutionSceneEditState.Applied && !receipt.MatchesRequest(request))
        {
            throw new InvalidDataException("The scene edit receipt does not match the submitted operation.");
        }
        return receipt;
    }

    private bool HasExpectedPayload()
    {
        int payloadCount = (placements.IsEmpty ? 0 : 1)
                           + (properties.IsDefaultOrEmpty ? 0 : 1)
                           + (animationParameter is null ? 0 : 1)
                           + (enabled is null ? 0 : 1)
                           + (subtreeChange is null ? 0 : 1)
                           + (elementChange is null ? 0 : 1)
                           + (metadata.IsDefaultOrEmpty ? 0 : 1);
        if (state != ScriptExecutionSceneEditState.Applied)
        {
            return payloadCount == 0;
        }
        if (payloadCount != 1)
        {
            return false;
        }
        var roots = new HashSet<Guid>();
        foreach (ScriptExecutionScenePlacementChange placement in placements)
        {
            ScriptExecutionSceneEdit.ValidateTarget(placement.target);
            ScriptExecutionSceneEdit.ValidatePlacement(placement.before);
            ScriptExecutionSceneEdit.ValidatePlacement(placement.after);
            if (!roots.Add(placement.target.persistentID))
            {
                return false;
            }
        }
        if (subtreeChange is { } change)
        {
            if (change.subtree is not { isValid: true } || !ScriptExecutionSceneEdit.RootsMatch(change.subtree, change.targets)
                || change.placements.IsDefaultOrEmpty || !ScriptExecutionSceneEdit.ValidSubtreePlacements(
                    change.placements,
                    change.targets.Length,
                    change.placements[0].scene
                )
            ) {
                return false;
            }
            foreach (ScriptExecutionSceneTarget target in change.targets)
            {
                ScriptExecutionSceneEdit.ValidateTarget(target);
            }
        }
        if (elementChange is { } element)
        {
            if (element.element is not { isValid: true, replay: { } replay }
                || replay.persistentID != element.target.persistentID || replay.persistentID == element.owner.persistentID
                || replay.persistentID == element.scene.persistentID
                || (element.element.kind == ScriptExecutionSceneElementKind.System) != (element.owner == element.scene)
            ) {
                return false;
            }
            ScriptExecutionSceneEdit.ValidateTarget(element.scene);
            ScriptExecutionSceneEdit.ValidateTarget(element.owner);
            ScriptExecutionSceneEdit.ValidateTarget(element.target);
        }
        return (properties.IsDefaultOrEmpty || ScriptExecutionSceneEdit.ValidProperties(properties)
                                               && properties.All(static entry => entry.change.expectedJson != entry.change.json))
               && (animationParameter is null || animationParameter.IsValid() && animationParameter.before != animationParameter.after)
               && (enabled is not { } activation || activation.before != activation.after)
               && (metadata.IsDefaultOrEmpty || ScriptExecutionSceneEdit.ValidMetadata(metadata, requireChanges: true));
    }

    private bool MatchesRequest(ScriptExecutionSceneEdit request)
        => request.operation switch
        {
            ScriptExecutionSceneEditOperation.Lookup => true,
            ScriptExecutionSceneEditOperation.Move => !placements.IsEmpty
        && placements.All(entry => request.targets.Contains(entry.target)
                                   && request.revisions.Any(revision => revision.scene == entry.before.scene)
                                   && entry.after.scene == request.destination && entry.after.parent == request.parent),
            ScriptExecutionSceneEditOperation.Place => !placements.IsEmpty && placements.SequenceEqual(request.placements),
            ScriptExecutionSceneEditOperation.SetProperties => !properties.IsDefaultOrEmpty
        && properties.All(actual => request.properties.Any(expected => expected.target == actual.target
        && expected.change.name == actual.change.name && expected.change.contract == actual.change.contract
        && expected.change.expectedJson == actual.change.expectedJson
        && (!request.requireExactProperties || expected.change.json == actual.change.json))),
            ScriptExecutionSceneEditOperation.SetAnimationParameter => animationParameter is { } parameter
        && request.animationParameter is { } expected && expected == parameter with { after = expected.after },
            ScriptExecutionSceneEditOperation.SetEnabled => enabled.HasValue && enabled == request.enabled,
            ScriptExecutionSceneEditOperation.CreateObject => subtreeChange is { existsAfter: true } created
        && created.targets.Length == 1 && created.placements[0].scene == request.destination
        && created.placements[0].parent == request.parent,
            ScriptExecutionSceneEditOperation.DuplicateSubtree => subtreeChange is { existsAfter: true } duplicate
        && duplicate.placements.SequenceEqual(request.subtreePlacements)
        && !duplicate.targets.Any(target => request.targets.Any(source => source.persistentID == target.persistentID)),
            ScriptExecutionSceneEditOperation.RestoreSubtree => subtreeChange is { existsAfter: true } restored
                                                                && restored.placements.SequenceEqual(request.subtreePlacements)
                                                                && MatchesSubtreeReplay(restored.subtree, request.subtree),
            ScriptExecutionSceneEditOperation.RemoveSubtree => subtreeChange is { existsAfter: false } removed
        && removed.placements.SequenceEqual(request.subtreePlacements) && removed.targets.SequenceEqual(request.targets)
        && MatchesSubtreeReplay(removed.subtree, request.subtree),
            ScriptExecutionSceneEditOperation.AddElement or ScriptExecutionSceneEditOperation.RemoveElement
            or ScriptExecutionSceneEditOperation.RestoreElement => MatchesElement(request),
            ScriptExecutionSceneEditOperation.SetMetadata => !metadata.IsDefaultOrEmpty
        && metadata.SequenceEqual(request.metadata.Where(static entry => entry.change.isChange)),
            _ => false
        };

    private bool MatchesElement(ScriptExecutionSceneEdit request)
        => elementChange is { } actual && request.element is { } expected
           && actual.scene == request.revisions[0].scene && actual.owner == request.targets[0]
           && actual.element.kind == expected.kind && actual.element.typeID == expected.typeID
           && actual.element.index == expected.index
           && (expected.replay is null || actual.element.replay == expected.replay)
           && (request.operation == ScriptExecutionSceneEditOperation.RemoveElement
               ? !actual.existsAfter && actual.target == request.targets[1]
               : actual.existsAfter);

    private static bool MatchesSubtreeReplay(
        ScriptExecutionSubtree actual,
        ScriptExecutionSubtree? replay
    ) => replay is null || actual.rootIDs.SequenceEqual(replay.rootIDs)
                           && actual.content == replay.content && actual.proof == replay.proof;
}

[JsonSerializable(typeof(ScriptExecutionSceneEdit))]
[JsonSerializable(typeof(ScriptExecutionSceneEditReceipt))]
[JsonSerializable(typeof(ScriptExecutionHierarchy))]
[JsonSerializable(typeof(ScriptExecutionHierarchyDelta))]
[JsonSerializable(typeof(ScriptExecutionInspection))]
internal sealed partial class SceneEditJsonContext : JsonSerializerContext;
