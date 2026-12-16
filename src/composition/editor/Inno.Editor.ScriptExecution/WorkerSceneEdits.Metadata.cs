using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Inno.Scene;
using Inno.Scene.Layers;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed partial class WorkerSceneEdits
{
    private ScriptExecutionSceneEditReceipt SetMetadata(ScriptExecutionSceneEdit edit)
    {
        List<(EngineObject target, ScriptExecutionSceneMetadataEdit entry)> changed = [];
        foreach (ScriptExecutionSceneMetadataEdit entry in edit.metadata)
        {
            EngineObject? target = Resolve<EngineObject>(entry.target);
            if (target is not (GameObject or GameScene))
            {
                return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
            }
            ScriptExecutionSceneMetadataChange change = entry.change;
            if (change.beforeLayer is >= GameLayer.MAX_COUNT || change.afterLayer is >= GameLayer.MAX_COUNT
                || target is GameScene && (change.beforeTag is not null || change.beforeLayer.HasValue)
                || change.activation.HasValue && (target is not GameObject || edit.metadata.Length != 1)
            ) {
                return Reply(ScriptExecutionSceneEditState.Rejected);
            }
            if (!MatchesMetadata(target, change, after: false))
            {
                return Reply(ScriptExecutionSceneEditState.Conflict);
            }
            if (change.isChange)
            {
                changed.Add((target, entry));
            }
        }
        if (changed.Count == 0)
        {
            return Reply(ScriptExecutionSceneEditState.NoChange);
        }

        int attempted = 0;
        try
        {
            foreach ((EngineObject target, ScriptExecutionSceneMetadataEdit entry) in changed)
            {
                attempted++;
                AssignMetadata(target, entry.change, after: true);
            }
            ImmutableArray<ScriptExecutionSceneMetadataEdit>.Builder results = ImmutableArray
                .CreateBuilder<ScriptExecutionSceneMetadataEdit>(changed.Count);
            foreach ((EngineObject target, ScriptExecutionSceneMetadataEdit entry) in changed)
            {
                if (Resolve<EngineObject>(entry.target) != target
                    || !MatchesMetadata(target, entry.change, after: true)
                ) {
                    throw new InvalidOperationException("The assigned object metadata could not be confirmed.");
                }
                results.Add(entry);
            }
            return new(edit.requestID, ScriptExecutionSceneEditState.Applied, [], metadata: results.MoveToImmutable());
        }
        catch (Exception)
        {
            for (int i = attempted - 1; i >= 0; i--)
            {
                (EngineObject target, ScriptExecutionSceneMetadataEdit entry) = changed[i];
                try
                {
                    if (Resolve<EngineObject>(entry.target) == target)
                    {
                        AssignMetadata(target, entry.change, after: false);
                    }
                }
                catch (Exception)
                {
                    // Still attempt to restore the remaining targets.
                }
            }
            return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
        }

        ScriptExecutionSceneEditReceipt Reply(ScriptExecutionSceneEditState state) => new(edit.requestID, state, []);
    }

    private static bool MatchesMetadata(
        EngineObject target,
        ScriptExecutionSceneMetadataChange change,
        bool after
    ) {
        string? name = after ? change.afterName : change.beforeName;
        string? tag = after ? change.afterTag : change.beforeTag;
        int? layer = after ? change.afterLayer : change.beforeLayer;
        if (target is GameScene scene)
        {
            return scene.name == name;
        }
        return target is GameObject gameObject && (name is null || gameObject.name == name)
               && (tag is null || gameObject.tag == tag)
               && (!layer.HasValue || gameObject.layer.index == layer)
               && (change.activation is not { } flag || gameObject.activeSelf == (after ? flag.after : flag.before));
    }

    private static void AssignMetadata(
        EngineObject target,
        ScriptExecutionSceneMetadataChange change,
        bool after
    ) {
        string? name = after ? change.afterName : change.beforeName;
        string? tag = after ? change.afterTag : change.beforeTag;
        int? layer = after ? change.afterLayer : change.beforeLayer;
        if (target is GameScene scene)
        {
            scene.name = name!;
            return;
        }
        GameObject gameObject = (GameObject)target;
        if (name is not null)
        {
            gameObject.name = name;
        }
        if (tag is not null)
        {
            gameObject.tag = tag;
        }
        if (layer is { } slot)
        {
            gameObject.layer = new GameLayer(slot);
        }
        if (change.activation is { } flag)
        {
            gameObject.SetActive(after ? flag.after : flag.before);
        }
    }
}
