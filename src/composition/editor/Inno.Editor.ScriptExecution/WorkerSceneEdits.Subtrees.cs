using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Inno.Core.Mathematics;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scene.Layers;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed partial class WorkerSceneEdits
{
    private readonly SceneSubtreeSerialization m_subtrees = new();
    private readonly byte[] m_structureProofKey = RandomNumberGenerator.GetBytes(32);

    private ScriptExecutionSceneEditReceipt EditSubtree(ScriptExecutionSceneEdit edit)
    {
        GameScene? scene = Resolve<GameScene>(edit.destination!.Value);
        if (scene is null)
        {
            return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
        }
        if (scene.hierarchyRevision != edit.revisions[0].revision)
        {
            return Reply(ScriptExecutionSceneEditState.Conflict);
        }
        ImmutableArray<ScriptExecutionScenePlacement> placements = edit.subtreePlacements;
        if (edit.operation == ScriptExecutionSceneEditOperation.CreateObject)
        {
            GameObject? parent = edit.parent is { } address ? Resolve<GameObject>(address) : null;
            if (edit.parent.HasValue && parent is null)
            {
                return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
            }
            if (parent is not null && parent.scene != scene)
            {
                return Reply(ScriptExecutionSceneEditState.Conflict);
            }
            placements = [new ScriptExecutionScenePlacement(edit.destination.Value, edit.parent, CountSiblings(scene, parent?.transform))];
        }
        var destinations = new (Transform? parent, int index)[placements.Length];
        for (int i = 0; i < placements.Length; i++)
        {
            ScriptExecutionScenePlacement placement = placements[i];
            GameObject? parent = placement.parent is { } address ? Resolve<GameObject>(address) : null;
            if (placement.parent.HasValue && parent is null)
            {
                return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
            }
            if (parent is not null && parent.scene != scene)
            {
                return Reply(ScriptExecutionSceneEditState.Conflict);
            }
            destinations[i] = (parent?.transform, placement.index);
        }

        bool remove = edit.operation == ScriptExecutionSceneEditOperation.RemoveSubtree;
        if (!remove && !CanInsert(scene, destinations))
        {
            return Reply(ScriptExecutionSceneEditState.Conflict);
        }
        if (edit.subtree is { } replay && !CryptographicOperations.FixedTimeEquals(
            Base64Url.DecodeFromChars(replay.proof),
            ProveSubtree(replay.rootIDs, replay.content, placements)
        )) {
            return Reply(ScriptExecutionSceneEditState.Rejected);
        }

        var sources = new GameObject[edit.targets.Length];
        if (sources.Length > 0)
        {
            var selected = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
            ImmutableArray<ScriptExecutionScenePlacement> expected = remove ? placements : edit.sourcePlacements;
            for (int i = 0; i < sources.Length; i++)
            {
                GameObject? source = Resolve<GameObject>(edit.targets[i]);
                if (source is null)
                {
                    return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
                }
                if (!MatchesPlacement(source, scene, expected[i]) || !selected.Add(source))
                {
                    return Reply(ScriptExecutionSceneEditState.Conflict);
                }
                sources[i] = source;
            }
            foreach (GameObject source in sources)
            {
                for (Transform? parent = source.transform.parent; parent is not null; parent = parent.parent)
                {
                    if (selected.Contains(parent.gameObject))
                    {
                        return Reply(ScriptExecutionSceneEditState.Conflict);
                    }
                }
            }
        }

        ulong revision = scene.presentationRevision;
        byte[]? data = null;
        if (sources.Length > 0)
        {
            try
            {
                if (remove)
                {
                    bool safe = m_subtrees.CanRemoveSelection(sources, serialization, owner.assets);
                    if (scene.presentationRevision != revision)
                    {
                        return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
                    }
                    if (!safe)
                    {
                        return Reply(ScriptExecutionSceneEditState.Conflict);
                    }
                }
                data = m_subtrees.CaptureSelection(sources, serialization, owner.assets, freshIdentities: !remove);
            }
            catch (Exception)
            {
                return Reply(
                    scene.presentationRevision == revision
                    ? ScriptExecutionSceneEditState.Fault
                    : ScriptExecutionSceneEditState.OutcomeUnknown
                );
            }
            if (scene.presentationRevision != revision)
            {
                return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
            }
            if (Base64Url.GetEncodedLength(data.Length) > ScriptExecutionSubtree.CONTENT_LIMIT)
            {
                return Reply(ScriptExecutionSceneEditState.Rejected);
            }
        }
        if (remove)
        {
            string content = Base64Url.EncodeToString(data!);
            if (edit.subtree is { } expected && content != expected.content)
            {
                return Reply(ScriptExecutionSceneEditState.Conflict);
            }
            ScriptExecutionSubtreeChange transition = CaptureTransition(sources, content, existsAfter: false);
            bool removed = true;
            foreach (GameObject source in sources)
            {
                try
                {
                    removed &= scene.DestroyObject(source);
                }
                catch (Exception)
                {
                    removed = false;
                }
            }
            return removed && transition.subtree.rootIDs.All(rootID => owner.scenes.FindCommitted<EngineObject>(rootID) is null)
                   ? new ScriptExecutionSceneEditReceipt(
                       edit.requestID,
                       ScriptExecutionSceneEditState.Applied,
                       [],
                       subtreeChange: transition
                   )
                   : Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
        }

        if (edit.subtree is { } before)
        {
            if (before.rootIDs.Any(rootID => owner.scenes.FindCommitted<EngineObject>(rootID) is not null))
            {
                return Reply(ScriptExecutionSceneEditState.Conflict);
            }
            data = Base64Url.DecodeFromChars(before.content);
        }
        if (edit.creation is { layer: >= GameLayer.MAX_COUNT })
        {
            return Reply(ScriptExecutionSceneEditState.Rejected);
        }
        IReadOnlyList<GameObject> created = [];
        try
        {
            if (data is not null)
            {
                created = m_subtrees.RestoreSelection(scene, data, serialization, owner.assets, destinations);
            }
            else if (edit.creation is { } initial)
            {
                GameObject child = scene.CreateObject(
                    initial.name,
                    new Vector3(initial.x, initial.y, initial.z),
                    destinations[0].parent,
                    initial.tag,
                    new GameLayer(initial.layer)
                );
                created = [child];
            }
            else
            {
                created = [scene.CreateObject(parent: destinations[0].parent)];
            }
            revision = scene.presentationRevision;
            string content = Base64Url.EncodeToString(m_subtrees.CaptureSelection(created, serialization, owner.assets));
            if (scene.presentationRevision != revision || content.Length > ScriptExecutionSubtree.CONTENT_LIMIT
                || (edit.subtree is { } expected && (content != expected.content
                || !created.Select(static root => root.identity.persistentID).SequenceEqual(expected.rootIDs)))
            ) {
                return RollBackCreation();
            }
            for (int i = 0; i < created.Count; i++)
            {
                if (!MatchesPlacement(created[i], scene, placements[i]))
                {
                    return RollBackCreation();
                }
            }
            return new(
                edit.requestID,
                ScriptExecutionSceneEditState.Applied,
                [],
                subtreeChange: CaptureTransition(created, content, existsAfter: true)
            );
        }
        catch (Exception)
        {
            return RollBackCreation();
        }

        ScriptExecutionSceneEditReceipt RollBackCreation()
        {
            foreach (GameObject root in created)
            {
                try
                {
                    if (root.isRuntimeValid)
                    {
                        _ = root.scene.DestroyObject(root);
                    }
                }
                catch (Exception)
                {
                    // Object cleanup cannot prove that lifecycle callbacks left the prior world unchanged.
                }
            }
            return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
        }

        ScriptExecutionSceneEditReceipt Reply(ScriptExecutionSceneEditState state) => new(edit.requestID, state, []);

        ScriptExecutionSubtreeChange CaptureTransition(
            IReadOnlyList<GameObject> roots,
            string content,
            bool existsAfter
        ) {
            ImmutableArray<ScriptExecutionSceneTarget> targets = roots.Select(CaptureTarget).ToImmutableArray();
            ImmutableArray<Guid> rootIDs = targets.Select(static target => target.persistentID).ToImmutableArray();
            string proof = Base64Url.EncodeToString(ProveSubtree(rootIDs, content, placements));
            return new ScriptExecutionSubtreeChange(targets, placements, new ScriptExecutionSubtree(rootIDs, content, proof), existsAfter);
        }
    }

    private byte[] ProveSubtree(
        ImmutableArray<Guid> rootIDs,
        string content,
        ImmutableArray<ScriptExecutionScenePlacement> placements
    ) {
        var message = new StringBuilder();
        for (int i = 0; i < placements.Length; i++)
        {
            ScriptExecutionScenePlacement placement = placements[i];
            message.Append(
                FormattableString.Invariant(
                    $"{rootIDs[i]:N}:{placement.scene.persistentID:N}:{placement.parent?.persistentID:N}:{placement.index};"
                )
            );
        }
        message.Append(content);
        return HMACSHA256.HashData(m_structureProofKey, Encoding.UTF8.GetBytes(message.ToString()));
    }

    private static bool MatchesPlacement(
        GameObject root,
        GameScene scene,
        ScriptExecutionScenePlacement expected
    ) => root.isRuntimeValid && root.scene == scene && root.transform.siblingIndex == expected.index
         && (root.transform.parent is { } parent ? CaptureTarget(parent.gameObject) : (ScriptExecutionSceneTarget?)null)
            == expected.parent;

    private static bool CanInsert(
        GameScene scene,
        (Transform? parent, int index)[] destinations
    ) {
        foreach (IGrouping<Transform?, (Transform? parent, int index)> siblings in destinations.GroupBy(static entry => entry.parent))
        {
            int count = CountSiblings(scene, siblings.Key);
            foreach ((_, int index) in siblings.OrderBy(static entry => entry.index))
            {
                if (index > count++)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static int CountSiblings(
        GameScene scene,
        Transform? parent
    ) => parent?.children.Count ?? scene.GetObjects().Count(static gameObject => gameObject.transform.parent is null);
}
