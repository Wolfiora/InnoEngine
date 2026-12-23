using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed partial class WorkerSceneEdits(
    RuntimeSession owner,
    TypeCatalog types,
    ScriptExecutionIdentity identity,
    SerializationRegistry serialization,
    EditorValueCodec valueCodec
) {
    private const int RECEIPT_LIMIT = 256;

    private readonly Dictionary<Guid, (byte[] fingerprint, ScriptExecutionSceneEditReceipt receipt)> m_receipts = [];
    private readonly Queue<Guid> m_order = new();
    private long m_lastSequence;
    private long m_projectionSequence;

    internal ScriptExecutionHierarchy? CaptureHierarchy(out string? rejection)
    {
        rejection = null;
        using IDisposable scope = owner.EnterExecutionScope();
        IReadOnlyList<GameScene> loaded = owner.scenes.loadedScenes;
        if (loaded.Count > ScriptExecutionSceneSet.SCENE_LIMIT)
        {
            rejection = $"The hierarchy exceeds the limit of {ScriptExecutionSceneSet.SCENE_LIMIT} loaded scenes.";
            return null;
        }
        ImmutableArray<ScriptExecutionHierarchyScene>.Builder scenes = ImmutableArray.CreateBuilder<ScriptExecutionHierarchyScene>(
            loaded.Count
        );
        int remaining = ScriptExecutionHierarchy.OBJECT_LIMIT;
        int membersRemaining = ScriptExecutionHierarchy.MEMBER_LIMIT;
        foreach (GameScene scene in loaded)
        {
            IReadOnlyList<GameObject> objects = scene.GetObjects();
            if (objects.Count > remaining)
            {
                rejection = $"The hierarchy exceeds the limit of {ScriptExecutionHierarchy.OBJECT_LIMIT} objects.";
                return null;
            }
            remaining -= objects.Count;
            ImmutableArray<ScriptExecutionHierarchyMember> systems = CaptureMembers(scene.GetSystems());
            if (systems.IsDefault)
            {
                rejection = $"The hierarchy exceeds the limit of {ScriptExecutionHierarchy.MEMBER_LIMIT} members.";
                return null;
            }
            ImmutableArray<ScriptExecutionHierarchyObject>.Builder entries = ImmutableArray.CreateBuilder<ScriptExecutionHierarchyObject>(
                objects.Count
            );
            foreach (GameObject gameObject in objects)
            {
                ImmutableArray<ScriptExecutionHierarchyMember> components = CaptureMembers(gameObject.GetComponents());
                if (components.IsDefault)
                {
                    rejection = $"The hierarchy exceeds the limit of {ScriptExecutionHierarchy.MEMBER_LIMIT} members.";
                    return null;
                }
                entries.Add(
                    new ScriptExecutionHierarchyObject(
                        CaptureTarget(gameObject),
                        gameObject.transform.parent is { } parent ? CaptureTarget(parent.gameObject) : null,
                        gameObject.name,
                        gameObject.transform.siblingIndex,
                        gameObject.activeSelf,
                        gameObject.tag,
                        gameObject.layer.index,
                        components
                    )
                );
            }
            scenes.Add(
                new ScriptExecutionHierarchyScene(
                    new ScriptExecutionSceneRevision(CaptureTarget(scene), scene.hierarchyRevision),
                    scene.name,
                    entries.MoveToImmutable(),
                    systems,
                    scene.elementRevision
                )
            );
        }
        return new(identity, checked(++m_projectionSequence), owner.scenes.activeScene?.identity.persistentID, scenes.MoveToImmutable());

        ImmutableArray<ScriptExecutionHierarchyMember> CaptureMembers(IReadOnlyList<EngineObject> members)
        {
            if (members.Count > membersRemaining)
            {
                return default;
            }
            membersRemaining -= members.Count;
            ImmutableArray<ScriptExecutionHierarchyMember>.Builder result = ImmutableArray.CreateBuilder<ScriptExecutionHierarchyMember>(
                members.Count
            );
            foreach (EngineObject member in members)
            {
                (TypeRef declaration, string display, bool missing) = member switch
                {
                    MissingGameBehavior component => (component.missingType, component.missingTypeName, true),
                    MissingGameSystem system => (system.missingType, system.missingTypeName, true),
                    _ => (types.GetTypeRef(member.GetType()), member.GetType().FullName ?? member.GetType().Name, false)
                };
                bool? enabled = ReadEnabled(member);
                result.Add(new ScriptExecutionHierarchyMember(CaptureTarget(member), declaration.stableID, display, missing, enabled));
            }
            return result.MoveToImmutable();
        }
    }

    internal (ReadOnlyMemory<byte> receipt, bool changed) Exchange(
        ReadOnlySpan<byte> payload,
        bool running
    ) {
        ScriptExecutionSceneEdit edit = ScriptExecutionSceneEdit.Decode(payload);
        byte[]? fingerprint = edit.operation == ScriptExecutionSceneEditOperation.Lookup ? null : SHA256.HashData(payload);
        if (m_receipts.TryGetValue(edit.requestID, out var existing))
        {
            bool matches = fingerprint is null || existing.fingerprint.AsSpan().SequenceEqual(fingerprint);
            return matches ? (existing.receipt.Encode(), false) : Reply(ScriptExecutionSceneEditState.Conflict);
        }
        if (fingerprint is null || edit.sequence <= m_lastSequence)
        {
            return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
        }

        using IDisposable scope = owner.EnterExecutionScope();
        ScriptExecutionSceneEditReceipt receipt = running
                                                  ? new ScriptExecutionSceneEditReceipt(
                                                      edit.requestID,
                                                      ScriptExecutionSceneEditState.Rejected,
                                                      []
                                                  )
                                                  : edit.operation switch
                                                  {
                                                      ScriptExecutionSceneEditOperation.Move => Move(edit),
                                                      ScriptExecutionSceneEditOperation.Place => Place(edit),
                                                      ScriptExecutionSceneEditOperation.SetProperties => SetProperties(edit),
                                                      ScriptExecutionSceneEditOperation.SetAnimationParameter => SetAnimationParameter(
                                                          edit
                                                      ),
                                                      ScriptExecutionSceneEditOperation.SetEnabled => SetEnabled(edit),
                                                      ScriptExecutionSceneEditOperation.SetMetadata => SetMetadata(edit),
                                                      ScriptExecutionSceneEditOperation.CreateObject
                                                      or ScriptExecutionSceneEditOperation.RestoreSubtree
                                                      or ScriptExecutionSceneEditOperation.RemoveSubtree
                                                      or ScriptExecutionSceneEditOperation.DuplicateSubtree
                                                          => EditSubtree(edit),
                                                      ScriptExecutionSceneEditOperation.AddElement
                                                      or ScriptExecutionSceneEditOperation.RemoveElement
                                                      or ScriptExecutionSceneEditOperation.RestoreElement => EditElement(edit),
                                                      _ => new ScriptExecutionSceneEditReceipt(
                                                          edit.requestID,
                                                          ScriptExecutionSceneEditState.Rejected,
                                                          []
                                                      )
                                                  };
        byte[] output = receipt.Encode();
        m_receipts.Add(edit.requestID, (fingerprint, receipt));
        m_order.Enqueue(edit.requestID);
        if (m_order.Count > RECEIPT_LIMIT)
        {
            m_receipts.Remove(m_order.Dequeue());
        }
        m_lastSequence = edit.sequence;
        return (output, receipt.state is ScriptExecutionSceneEditState.Applied or ScriptExecutionSceneEditState.OutcomeUnknown);

        (ReadOnlyMemory<byte>, bool) Reply(ScriptExecutionSceneEditState state)
            => (new ScriptExecutionSceneEditReceipt(edit.requestID, state, []).Encode(), false);
    }

    private ScriptExecutionSceneEditReceipt Move(ScriptExecutionSceneEdit edit)
    {
        SceneWorld world = owner.scenes;
        GameScene? destination = Resolve<GameScene>(edit.destination!.Value);
        GameObject? parent = edit.parent is { } parentTarget ? Resolve<GameObject>(parentTarget) : null;
        if (destination is null || edit.parent.HasValue && parent is null)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.TargetUnavailable, []);
        }
        var revisions = new Dictionary<GameScene, ulong>(ReferenceEqualityComparer.Instance);
        foreach (ScriptExecutionSceneRevision expectation in edit.revisions)
        {
            GameScene? scene = Resolve<GameScene>(expectation.scene);
            if (scene is null)
            {
                return new(edit.requestID, ScriptExecutionSceneEditState.TargetUnavailable, []);
            }
            if (!revisions.TryAdd(scene, expectation.revision) || scene.hierarchyRevision != expectation.revision)
            {
                return new(edit.requestID, ScriptExecutionSceneEditState.Conflict, []);
            }
        }
        var targets = new RuntimeIdentity[edit.targets.Length];
        var affectedScenes = new HashSet<GameScene>(ReferenceEqualityComparer.Instance) { destination };
        for (int index = 0; index < targets.Length; index++)
        {
            GameObject? gameObject = Resolve<GameObject>(edit.targets[index]);
            if (gameObject is null)
            {
                return new(edit.requestID, ScriptExecutionSceneEditState.TargetUnavailable, []);
            }
            affectedScenes.Add(gameObject.scene);
            targets[index] = Address(edit.targets[index]);
        }
        if (!affectedScenes.SetEquals(revisions.Keys))
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.Conflict, []);
        }

        IReadOnlyList<SceneObjectPlacementChange> placements;
        try
        {
            placements = world.MoveGameObjects(
                targets,
                Address(edit.destination.Value),
                edit.parent is { } parentReference ? Address(parentReference) : null,
                edit.index ?? int.MaxValue
            );
        }
        catch (InvalidOperationException)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.Rejected, []);
        }
        if (placements.Count == 0)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.NoChange, []);
        }
        ImmutableArray<ScriptExecutionScenePlacementChange>.Builder changes = ImmutableArray
            .CreateBuilder<ScriptExecutionScenePlacementChange>(placements.Count);
        foreach (SceneObjectPlacementChange placement in placements)
        {
            changes.Add(
                new ScriptExecutionScenePlacementChange(
                    CaptureTarget(world.FindCommitted<GameObject>(placement.before.objectID)!),
                    CapturePlacement(placement.before),
                    CapturePlacement(placement.after)
                )
            );
        }
        return new(edit.requestID, ScriptExecutionSceneEditState.Applied, changes.MoveToImmutable());
    }

    private ScriptExecutionSceneEditReceipt Place(ScriptExecutionSceneEdit edit)
    {
        var destination = new List<SceneObjectPlacement>(edit.placements.Length);
        bool changed = false;
        foreach (ScriptExecutionScenePlacementChange item in edit.placements)
        {
            GameObject? root = Resolve<GameObject>(item.target);
            if (root is null
                || Resolve<GameScene>(item.before.scene) is null
                || Resolve<GameScene>(item.after.scene) is null
                || item.before.parent is { } oldParent && Resolve<GameObject>(oldParent) is null
                || item.after.parent is { } newParent && Resolve<GameObject>(newParent) is null
            ) {
                return new(edit.requestID, ScriptExecutionSceneEditState.TargetUnavailable, []);
            }
            var current = new ScriptExecutionScenePlacement(
                CaptureTarget(root.scene),
                root.transform.parent is { } parent ? CaptureTarget(parent.gameObject) : null,
                root.transform.siblingIndex
            );
            if (current != item.before)
            {
                return new(edit.requestID, ScriptExecutionSceneEditState.Conflict, []);
            }
            changed |= current != item.after;
            destination.Add(
                new SceneObjectPlacement(
                    item.after.scene.persistentID,
                    item.target.persistentID,
                    item.after.parent?.persistentID,
                    item.after.index
                )
            );
        }
        if (!changed)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.NoChange, []);
        }
        try
        {
            owner.scenes.SetGameObjectPlacements(destination);
        }
        catch (InvalidOperationException)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.Conflict, []);
        }
        return new(edit.requestID, ScriptExecutionSceneEditState.Applied, edit.placements);
    }

    private ScriptExecutionScenePlacement CapturePlacement(SceneObjectPlacement placement)
        => new(
            CaptureTarget(owner.scenes.FindCommitted<GameScene>(placement.sceneID)!),
            placement.parentID is Guid id ? CaptureTarget(owner.scenes.FindCommitted<GameObject>(id)!) : null,
            placement.siblingIndex
        );

    private ScriptExecutionSceneEditReceipt SetEnabled(ScriptExecutionSceneEdit edit)
    {
        ScriptExecutionSceneTarget address = edit.targets[0];
        EngineObject? target = Resolve<EngineObject>(address);
        if (target is null)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.TargetUnavailable, []);
        }
        if (ReadEnabled(target) is not { } before || target is MissingGameSystem)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.Rejected, []);
        }
        ScriptExecutionSceneEnabledChange change = edit.enabled!.Value;
        if (before != change.before)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.Conflict, []);
        }
        if (before == change.after)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.NoChange, []);
        }

        try
        {
            switch (target)
            {
                case GameObject gameObject:
                    gameObject.SetActive(change.after);
                    break;
                case GameBehavior behavior:
                    behavior.enabled = change.after;
                    break;
                case GameSystem system:
                    system.enabled = change.after;
                    break;
            }
            if (Resolve<EngineObject>(address) == target && ReadEnabled(target) is { } after && after != before)
            {
                return new ScriptExecutionSceneEditReceipt(
                    edit.requestID,
                    ScriptExecutionSceneEditState.Applied,
                    [],
                    enabled: new ScriptExecutionSceneEnabledChange(before, after)
                );
            }
        }
        catch (Exception)
        {
            return new(edit.requestID, ScriptExecutionSceneEditState.OutcomeUnknown, []);
        }
        return new(edit.requestID, ScriptExecutionSceneEditState.OutcomeUnknown, []);
    }

    private TObject? Resolve<TObject>(ScriptExecutionSceneTarget target)
        where TObject : EngineObject
            => owner.scenes.FindCommitted<TObject>(Address(target)) is { } value
               && value.identity.persistentID == target.persistentID ? value : null;

    private RuntimeIdentity Address(ScriptExecutionSceneTarget target)
        => new(owner.identities.domainID, target.runtimeID);

    private static bool? ReadEnabled(EngineObject target)
        => target switch
    {
        GameObject gameObject => gameObject.activeSelf,
        Transform or MissingGameBehavior => null,
        GameBehavior behavior => behavior.enabled,
        GameSystem system => system.enabled,
        _ => null
    };

    private static ScriptExecutionSceneTarget CaptureTarget(EngineObject target)
        => new(
            target.identity.persistentID,
            target.identity.runtimeID
            ?? throw new InvalidOperationException("A published hierarchy target is not registered.")
        );
}
