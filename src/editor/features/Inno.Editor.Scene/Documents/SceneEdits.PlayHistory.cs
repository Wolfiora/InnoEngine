using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Identity;
using Inno.Core.Jobs;
using Inno.Editor.Interactions;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

using EditOwner = Inno.Editor.Scene.PlaySceneHistoryData.PropertyBinding;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private PendingPlayEdit? m_pendingPlayEdit;

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        AdvanceAuthoringCommand();
        AdvanceConvertedProperties();
        AdvanceInteractions();
        AdvanceLiveEdit();
        if (m_pendingPlayEdit is { exchange.IsCompleted: true } pending)
        {
            CompletePlayEdit(pending);
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        RetireInteractions();
        m_editorSources = null;
        CancelAuthoringCommand();
        CancelConvertedProperties();
        RetireLiveEdit();
        if (m_pendingPlayEdit is not { } pending)
        {
            return;
        }
        if (pending.exchange.IsCompleted)
        {
            CompletePlayEdit(pending);
        }
        else
        {
            m_pendingPlayEdit = null;
            pending.historyLease.Dispose();
            _ = CompleteRetiredEditAsync(pending);
        }
    }

    internal IDisposable? ObservePlayTransition(PlaySceneHistoryData data)
        => data.properties.IsEmpty ? null : m_workspace.playHierarchy?.ObserveHistoryProperties(data);

    internal EditorHistoryAvailability CheckPlayTransition(
        PlaySceneHistoryData data,
        EditorHistoryDirection direction,
        out PlaySceneProjection? remote
    ) {
        remote = m_workspace.playHierarchy;
        if (remote?.session.active is not { } identity || identity.sessionID != data.sessionID)
        {
            return EditorHistoryAvailability.Unavailable("The worker generation that applied this edit has retired.");
        }
        bool rebound = identity.generation != data.generation;
        if (rebound && (data.properties.IsEmpty || !remote.session.PreservesCheckpoint(data.sessionID, data.generation)))
        {
            return EditorHistoryAvailability.Unavailable("The worker generation that applied this edit has retired.");
        }
        if (!(data.properties.IsEmpty ? remote.session.canSubmitSceneEdit : remote.session.canSubmitPropertyEdit))
        {
            return EditorHistoryAvailability.Unavailable("Wait for the pending Play operation to finish.");
        }
        bool undo = direction == EditorHistoryDirection.Undo;
        if (data.elementChange is { } element)
        {
            bool remove = undo == element.existsAfter;
            bool component = element.edit.kind == ScriptExecutionSceneElementKind.Component;
            SceneObjectKind ownerKind = component ? SceneObjectKind.Object : SceneObjectKind.Scene;
            SceneObjectKind kind = component ? SceneObjectKind.Component : SceneObjectKind.System;
            if (remote.FindPersistent(element.ownerID) is not { } owner || owner.kind != ownerKind
                || owner.scene.persistentID != element.sceneID || !owner.elementRevision.HasValue
                || remote.GetMembers(owner.reference, ownerKind) is not { } members
            ) {
                return EditorHistoryAvailability.Unavailable("The recorded element owner no longer matches.");
            }
            SceneObjectSnapshot? member = remote.FindPersistent(element.edit.replay!.persistentID);
            if (remove
                ? member is null || member.kind != kind || member.typeID != element.edit.typeID
                  || member.collectionIndex != element.edit.index || member.parent != owner.reference
                : member is not null || element.edit.index > members.Count
            ) {
                return EditorHistoryAvailability.Unavailable("The recorded element or its placement no longer matches.");
            }
        }
        else if (data.subtreeChange is { } subtree)
        {
            bool remove = undo == subtree.existsAfter;
            for (int i = 0; i < subtree.placements.Length; i++)
            {
                Guid rootID = subtree.subtree.rootIDs[i];
                PlaySceneHistoryData.Placement placement = subtree.placements[i];
                if (remove
                    ? !MatchesPlacement(remote, rootID, placement)
                    : !IsEditablePlacement(remote, placement) || remote.FindPersistent(rootID) is not null
                ) {
                    return EditorHistoryAvailability.Unavailable("A recorded subtree or its placement no longer matches.");
                }
            }
        }
        else if (!data.properties.IsEmpty)
        {
            foreach (PlaySceneHistoryData.PropertyChange entry in data.properties)
            {
                if (remote.FindPersistent(entry.targetID) is not { isMissing: false } target)
                {
                    return EditorHistoryAvailability.Unavailable("A property owner has retired.");
                }
                if (rebound && CheckReboundProperty(remote, target, entry, undo) is { } failure)
                {
                    return failure;
                }
            }
        }
        else if (!data.metadata.IsEmpty)
        {
            foreach (PlaySceneHistoryData.MetadataChange entry in data.metadata)
            {
                if (remote.FindPersistent(entry.targetID) is not { isEditable: true } snapshot)
                {
                    return EditorHistoryAvailability.Unavailable("A metadata owner has retired.");
                }
                ScriptExecutionSceneMetadataChange change = entry.change;
                string? expectedTag = undo ? change.afterTag : change.beforeTag;
                int? expectedLayer = undo ? change.afterLayer : change.beforeLayer;
                string? expectedName = undo ? change.afterName : change.beforeName;
                if (expectedTag is not null && snapshot.tag != expectedTag
                    || expectedLayer.HasValue && snapshot.layerIndex != expectedLayer
                    || expectedName is not null && snapshot.name != expectedName
                    || change.activation is { } flag && snapshot.isEnabled != (undo ? flag.after : flag.before)
                ) {
                    return EditorHistoryAvailability.Unavailable("The projected metadata no longer matches.");
                }
            }
        }
        else if (data.valueTargetID is { } valueTarget)
        {
            if (remote.FindPersistent(valueTarget) is not { isMissing: false } snapshot)
            {
                return EditorHistoryAvailability.Unavailable("The value owner has retired.");
            }
            if (data.enabled is { } enabled && snapshot.isEnabled != (undo ? enabled.after : enabled.before))
            {
                return EditorHistoryAvailability.Unavailable("The projected activation flag no longer matches.");
            }
        }
        else
        {
            foreach (PlaySceneHistoryData.PlacementChange change in data.placements)
            {
                if (!MatchesPlacement(remote, change.targetID, undo ? change.after : change.before)
                    || !IsEditablePlacement(remote, undo ? change.before : change.after)
                ) {
                    return EditorHistoryAvailability.Unavailable("A projected object or parent no longer matches the recorded placement.");
                }
            }
        }
        return EditorHistoryAvailability.Available();
    }

    internal async ValueTask<SceneEditResult> ApplyPlayTransitionAsync(
        PlaySceneHistoryData data,
        EditorHistoryDirection direction
    ) {
        EditorHistoryAvailability availability = CheckPlayTransition(data, direction, out PlaySceneProjection? remote);
        if (!availability.isAvailable)
        {
            return new(SceneEditStatus.Rejected, availability.message);
        }
        if (remote?.session.active is not { } identity)
        {
            return new(SceneEditStatus.TargetUnavailable, "The worker generation that applied this edit has retired.");
        }
        long sequence = remote.NextEditSequence();
        Guid requestID = ScriptExecutionSceneEdit.CreateRequestID(sequence);
        bool undo = direction == EditorHistoryDirection.Undo;
        if (data.elementChange is { } element)
        {
            bool remove = undo == element.existsAfter;
            ScriptExecutionSceneTarget owner = Resolve(element.ownerID);
            SceneObjectSnapshot scene = remote.FindPersistent(element.sceneID)!;
            var elementEdit = new ScriptExecutionSceneEdit(
                requestID,
                sequence,
                remove ? ScriptExecutionSceneEditOperation.RemoveElement : ScriptExecutionSceneEditOperation.RestoreElement,
                remove ? [owner, Resolve(element.edit.replay!.persistentID)] : [owner],
                [new ScriptExecutionSceneRevision(ToWorkerTarget(scene.reference), scene.hierarchyRevision, scene.elementRevision)],
                // Undo an addition by identity. Simulation can advance its fields before the next command.
                // Keep the signed creation snapshot for redo.
                element: remove && undo ? element.edit with { replay = null } : element.edit
            );
            return ToEditResult(await remote.session.ExchangeSceneEditAsync(identity, elementEdit).ConfigureAwait(false));
        }
        if (data.subtreeChange is { } subtree)
        {
            bool remove = undo == subtree.existsAfter;
            ImmutableArray<ScriptExecutionScenePlacement> placements = subtree.placements.Select(ResolvePlacement).ToImmutableArray();
            ScriptExecutionSceneTarget scene = placements[0].scene;
            ulong revision = remote.FindPersistent(subtree.placements[0].sceneID)!.hierarchyRevision;
            var subtreeEdit = new ScriptExecutionSceneEdit(
                requestID,
                sequence,
                remove ? ScriptExecutionSceneEditOperation.RemoveSubtree : ScriptExecutionSceneEditOperation.RestoreSubtree,
                remove ? subtree.subtree.rootIDs.Select(Resolve).ToImmutableArray() : [],
                [new ScriptExecutionSceneRevision(scene, revision)],
                destination: scene,
                subtree: subtree.subtree,
                subtreePlacements: placements
            );
            return ToEditResult(await remote.session.ExchangeSceneEditAsync(identity, subtreeEdit).ConfigureAwait(false));
        }
        if (!data.properties.IsEmpty)
        {
            ImmutableArray<ScriptExecutionScenePropertyEdit>.Builder properties = ImmutableArray
                .CreateBuilder<ScriptExecutionScenePropertyEdit>(data.properties.Length);
            for (int index = 0; index < data.properties.Length; index++)
            {
                PlaySceneHistoryData.PropertyChange entry = data.properties[undo ? data.properties.Length - index - 1 : index];
                ScriptExecutionPropertyChange change = entry.change;
                properties.Add(
                    new ScriptExecutionScenePropertyEdit(
                        Resolve(entry.targetID),
                        undo ? change with { expectedJson = change.json, json = change.expectedJson } : change
                    )
                );
            }
            var propertyEdit = new ScriptExecutionSceneEdit(
                requestID,
                sequence,
                ScriptExecutionSceneEditOperation.SetProperties,
                [],
                [],
                properties: properties.MoveToImmutable(),
                requireExactProperties: true
            );
            return ToEditResult(await remote.session.ExchangeSceneEditAsync(identity, propertyEdit).ConfigureAwait(false));
        }
        if (!data.metadata.IsEmpty)
        {
            ImmutableArray<ScriptExecutionSceneMetadataEdit>.Builder requestMetadata = ImmutableArray
                .CreateBuilder<ScriptExecutionSceneMetadataEdit>(data.metadata.Length);
            foreach (PlaySceneHistoryData.MetadataChange entry in data.metadata)
            {
                ScriptExecutionSceneMetadataChange change = entry.change;
                requestMetadata.Add(
                    new ScriptExecutionSceneMetadataEdit(
                        Resolve(entry.targetID),
                        undo
                        ? new ScriptExecutionSceneMetadataChange(
                            change.afterTag,
                            change.beforeTag,
                            change.afterLayer,
                            change.beforeLayer,
                            change.afterName,
                            change.beforeName,
                            change.activation is { } flag ? new ScriptExecutionSceneEnabledChange(flag.after, flag.before) : null
                        )
                        : change
                    )
                );
            }
            var metadataEdit = new ScriptExecutionSceneEdit(
                requestID,
                sequence,
                ScriptExecutionSceneEditOperation.SetMetadata,
                [],
                [],
                metadata: requestMetadata.MoveToImmutable()
            );
            return ToEditResult(await remote.session.ExchangeSceneEditAsync(identity, metadataEdit).ConfigureAwait(false));
        }
        if (data.valueTargetID is { } valueTarget)
        {
            ScriptExecutionAnimationParameterChange? parameter = data.animationParameter;
            ScriptExecutionSceneEnabledChange? enabled = data.enabled;
            var valueEdit = new ScriptExecutionSceneEdit(
                requestID,
                sequence,
                parameter is not null
                ? ScriptExecutionSceneEditOperation.SetAnimationParameter
                : ScriptExecutionSceneEditOperation.SetEnabled,
                [Resolve(valueTarget)],
                [],
                animationParameter: undo && parameter is not null
                                    ? parameter with { before = parameter.after, after = parameter.before }
                                    : parameter,
                enabled: undo && enabled is { } change ? new ScriptExecutionSceneEnabledChange(change.after, change.before) : enabled
            );
            return ToEditResult(await remote.session.ExchangeSceneEditAsync(identity, valueEdit).ConfigureAwait(false));
        }
        var request = new ScriptExecutionSceneEdit(
            requestID,
            sequence,
            ScriptExecutionSceneEditOperation.Place,
            [],
            [],
            placements: data.placements.Select(change => new ScriptExecutionScenePlacementChange(
                Resolve(change.targetID),
                ResolvePlacement(undo ? change.after : change.before),
                ResolvePlacement(undo ? change.before : change.after)
            )).ToImmutableArray()
        );
        return ToEditResult(await remote.session.ExchangeSceneEditAsync(identity, request).ConfigureAwait(false));

        ScriptExecutionSceneTarget Resolve(Guid id) => ToWorkerTarget(remote.FindPersistent(id)!.reference);

        ScriptExecutionScenePlacement ResolvePlacement(PlaySceneHistoryData.Placement placement)
            => new(Resolve(placement.sceneID), placement.parentID is { } parent ? Resolve(parent) : null, placement.index);
    }

    private EditorHistoryAvailability? CheckReboundProperty(
        PlaySceneProjection remote,
        SceneObjectSnapshot target,
        PlaySceneHistoryData.PropertyChange entry,
        bool undo
    ) {
        string name = entry.change.name;
        if (!entry.binding.MatchesOwner(target))
        {
            return EditorHistoryAvailability.Unavailable($"The recorded owner, type or placement for '{name}' cannot be confirmed.");
        }
        if (!remote.HasHistorySample(target.reference))
        {
            return EditorHistoryAvailability.Unavailable($"Waiting for the current worker to project '{name}'.");
        }
        ScenePropertySnapshot? row = remote.FindProperty(target.reference, name);
        if (row is null)
        {
            return EditorHistoryAvailability.Unavailable($"The current worker no longer exposes '{name}'.");
        }
        if (row.json is null || row.contracts.FirstOrDefault()?.contract != entry.change.contract
            || !EditOwner.IsPortable(row)
        ) {
            return EditorHistoryAvailability.Unavailable($"The current worker no longer exposes the recorded contract for '{name}'.");
        }
        if (row.inspection.isReadOnly)
        {
            return EditorHistoryAvailability.Unavailable($"The current worker no longer allows writes to '{name}'.");
        }
        if (row.json != (undo ? entry.change.json : entry.change.expectedJson))
        {
            return EditorHistoryAvailability.Unavailable($"The current value of '{name}' does not match History.");
        }
        return null;
    }

    private ImmutableDictionary<ScriptExecutionSceneTarget, EditOwner>? CapturePropertyBindings(
        PlaySceneProjection remote,
        ImmutableArray<ScriptExecutionScenePropertyEdit> properties
    ) {
        if (properties.IsDefaultOrEmpty)
        {
            return ImmutableDictionary<ScriptExecutionSceneTarget, EditOwner>.Empty;
        }
        // One-shot queries release their inspection before submission. The worker verifies each contract on write.
        ImmutableDictionary<ScriptExecutionSceneTarget, EditOwner>.Builder bindings = ImmutableDictionary
            .CreateBuilder<ScriptExecutionSceneTarget, EditOwner>();
        foreach (ScriptExecutionScenePropertyEdit entry in properties)
        {
            if (bindings.ContainsKey(entry.target))
            {
                continue;
            }
            if (remote.Find(entry.target) is not { isMissing: false } target)
            {
                return null;
            }
            bindings.Add(entry.target, EditOwner.Capture(target));
        }
        return bindings.ToImmutable();
    }

    private ValueTask<SceneEditResult> SubmitPlayEditAsync(
        PlaySceneProjection remote,
        ScriptExecutionSceneEdit request,
        string historyName,
        CancellationToken cancellationToken
    ) {
        if (remote.session.active is not { } identity)
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.TargetUnavailable, "The Play generation has retired."));
        }
        if (CapturePropertyBindings(remote, request.properties) is not { } bindings)
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.TargetUnavailable, "A property owner has retired."));
        }
        IDisposable lease = m_interactions.history.ReserveIndependentChange();
        try
        {
            bool hasValueTarget = request.operation is ScriptExecutionSceneEditOperation.SetAnimationParameter
                                  or ScriptExecutionSceneEditOperation.SetEnabled;
            Task<(ScriptExecutionSceneEditReceipt receipt, byte[]? history)> exchange = PreparePlayEditAsync(
                remote.session.ExchangeSceneEditAsync(identity, request, cancellationToken),
                identity,
                hasValueTarget ? request.targets[0] : null,
                bindings
            );
            var completion = new TaskCompletionSource<SceneEditResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = new PendingPlayEdit(
                remote,
                identity,
                remote.domain,
                historyName,
                lease,
                exchange,
                completion
            );
            m_pendingPlayEdit = pending;
            if (exchange.IsCompleted)
            {
                CompletePlayEdit(pending);
            }
            return new(completion.Task);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private void CompletePlayEdit(PendingPlayEdit pending)
    {
        m_pendingPlayEdit = null;
        pending.historyLease.Dispose();
        try
        {
            (ScriptExecutionSceneEditReceipt receipt, byte[]? history) = pending.exchange.GetAwaiter().GetResult();
            if (history is not null && ReferenceEquals(m_workspace.playHierarchy, pending.remote))
            {
                ScriptExecutionSession session = pending.remote.session;
                bool sameGeneration = session.active == pending.identity;
                if (sameGeneration)
                {
                    pending.remote.PublishPropertyValues(receipt.properties);
                }
                bool portable = !receipt.properties.IsDefaultOrEmpty
                                && session.PreservesCheckpoint(pending.identity.sessionID, pending.identity.generation);
                if (sameGeneration || portable)
                {
                    m_interactions.history.RecordApplied(
                        pending.historyName,
                        new EditorHistoryChange(PlaySceneHistoryHandler.KIND, EditorHistoryPayload.FromBytes(history))
                    );
                }
            }
            pending.completion.SetResult(ToPlayEditResult(pending, receipt));
        }
        catch (Exception exception)
        {
            pending.completion.SetException(exception);
        }
    }

    private static async Task<(ScriptExecutionSceneEditReceipt receipt, byte[]? history)> PreparePlayEditAsync(
        ValueTask<ScriptExecutionSceneEditReceipt> exchange,
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneTarget? valueTarget,
        ImmutableDictionary<ScriptExecutionSceneTarget, EditOwner> bindings
    ) {
        ScriptExecutionSceneEditReceipt receipt = await exchange.ConfigureAwait(false);
        if (receipt.state != ScriptExecutionSceneEditState.Applied)
        {
            return (receipt, null);
        }

        // Only detached data crosses this boundary. After the worker commits, caller cancellation cannot discard history.
        byte[] history = await JobResourceManager.instance.RunAsync(
            () => PlaySceneHistoryData.Capture(identity, valueTarget, receipt, bindings).Encode()
        ).ConfigureAwait(false);
        return (receipt, history);
    }

    private static async Task CompleteRetiredEditAsync(PendingPlayEdit pending)
    {
        try
        {
            pending.completion.SetResult(ToPlayEditResult(pending, (await pending.exchange.ConfigureAwait(false)).receipt));
        }
        catch (Exception exception)
        {
            pending.completion.SetException(exception);
        }
    }

    private static SceneEditResult ToPlayEditResult(
        PendingPlayEdit pending,
        ScriptExecutionSceneEditReceipt receipt
    ) {
        SceneEditResult result = ToEditResult(receipt);
        if (receipt.elementChange is { existsAfter: true } element)
        {
            ScriptExecutionSceneTarget target = element.target;
            return result with
            {
                createdObjects = [new EditorObjectReference(new RuntimeIdentity(pending.domain, target.runtimeID), target.persistentID)]
            };
        }
        return receipt.subtreeChange is { existsAfter: true } change
               ? result with
               {
                   createdObjects = change.targets.Select(target =>
                       new EditorObjectReference(
                           new RuntimeIdentity(pending.domain, target.runtimeID),
                           target.persistentID
                       )).ToImmutableArray()
               }
               : result;
    }

    private static bool MatchesPlacement(
        PlaySceneProjection remote,
        Guid targetID,
        PlaySceneHistoryData.Placement placement
    ) => IsEditablePlacement(remote, placement)
         && remote.FindPersistent(targetID) is { kind: SceneObjectKind.Object, isEditable: true } snapshot
         && snapshot.scene.persistentID == placement.sceneID
         && snapshot.siblingIndex == placement.index
         && snapshot.parent is { } owner
         && owner.persistentID == (placement.parentID ?? placement.sceneID);

    private static bool IsEditablePlacement(
        PlaySceneProjection remote,
        PlaySceneHistoryData.Placement placement
    ) => remote.FindPersistent(placement.sceneID) is { kind: SceneObjectKind.Scene, isEditable: true }
         && (placement.parentID is not { } parent
             || remote.FindPersistent(parent) is { kind: SceneObjectKind.Object, isEditable: true } owner
                && owner.scene.persistentID == placement.sceneID);

    private sealed record PendingPlayEdit(
        PlaySceneProjection remote,
        ScriptExecutionIdentity identity,
        IdentityDomainID domain,
        string historyName,
        IDisposable historyLease,
        Task<(ScriptExecutionSceneEditReceipt receipt, byte[]? history)> exchange,
        TaskCompletionSource<SceneEditResult> completion
    );
}
