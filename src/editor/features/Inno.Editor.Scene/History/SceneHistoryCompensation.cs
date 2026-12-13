using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Scene;

namespace Inno.Editor.Scene;

internal sealed class SceneHistoryCompensation(EditorSceneWorkspace workspace)
{
    internal SceneHistoryCompensationResult RemoveCreatedObjects(
        GameScene scene,
        IReadOnlySet<GameObject> existing,
        string description
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        GameObject[] created = scene.GetObjects()
            .Where(gameObject => !existing.Contains(gameObject))
            .ToArray();
        List<string> messages = [];
        bool statePreserved = true;
        for (int i = 0; i < created.Length; i++)
        {
            GameObject gameObject = created[i];
            SceneHistoryCompensationResult result = Remove(
                gameObject,
                () => scene.DestroyObject(gameObject),
                $"{description} GameObject '{gameObject.identity.persistentID}'"
            );
            statePreserved &= result.statePreserved;
            if (!string.IsNullOrWhiteSpace(result.message))
            {
                messages.Add(result.message);
            }
        }

        GameObject[] survivors = scene.GetObjects()
            .Where(gameObject => !existing.Contains(gameObject))
            .ToArray();
        if (survivors.Length != 0)
        {
            statePreserved = false;
            messages.Add($"{description} left {survivors.Length} untracked GameObject(s) in the scene.");
        }
        return new SceneHistoryCompensationResult(statePreserved, string.Join(" ", messages));
    }

    internal SceneHistoryCompensationResult Remove(
        EngineObject target,
        Func<bool> remove,
        string description
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        Guid persistentID = target.identity.persistentID;
        Exception? failure = null;
        bool reportedRemoved = false;
        try
        {
            reportedRemoved = remove();
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        bool remainsRegistered = ReferenceEquals(workspace.Find<EngineObject>(persistentID), target);
        if (target.isDestroyed && !remainsRegistered)
        {
            return new SceneHistoryCompensationResult(
                statePreserved: true,
                failure is null
                ? string.Empty
                : $"{description} was removed, but its destruction callback failed: {failure.Message}"
            );
        }

        if (failure is not null)
        {
            return new SceneHistoryCompensationResult(
                statePreserved: false,
                $"{description} did not reach the destroyed and unregistered postcondition "
                + $"after removal threw: {failure.Message}"
            );
        }
        return new SceneHistoryCompensationResult(
            statePreserved: false,
            reportedRemoved
            ? $"{description} reported successful removal but did not reach the destroyed and unregistered postcondition."
            : $"{description} could not be fully destroyed and unregistered."
        );
    }
}

internal readonly record struct SceneHistoryCompensationResult(
    bool statePreserved,
    string message
);
