using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scene.Layers;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Moves a loaded scene to a hierarchy index and records the two integer positions.
    /// </summary>
    /// <param name="scene">
    /// The loaded scene to reorder.
    /// </param>
    /// <param name="sceneIndex">
    /// The requested hierarchy index.
    /// </param>
    /// <param name="historyName">
    /// The user-facing history entry name.
    /// </param>
    private void SetLocalSceneIndex(
        GameScene scene,
        int sceneIndex,
        string historyName = "Reorder Scene"
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrWhiteSpace(historyName);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        int beforeIndex = m_workspace.world.GetSceneIndex(scene);
        int afterIndex;
        try
        {
            m_workspace.world.SetSceneIndex(scene, sceneIndex);
            afterIndex = m_workspace.world.GetSceneIndex(scene);
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () => m_workspace.world.SetSceneIndex(scene, beforeIndex));
            throw;
        }
        if (beforeIndex == afterIndex)
        {
            return;
        }
        var data = new SceneOrderHistoryData(scene.identity.persistentID, beforeIndex, afterIndex);
        RecordWithRollback(
            () => m_interactions.history.RecordApplied(
                historyName,
                new EditorHistoryChange(SceneHistoryKinds.ORDER, EditorHistoryPayload.FromBytes(data.Encode()))
            ),
            () => m_workspace.world.SetSceneIndex(scene, beforeIndex)
        );
    }

    private void RestorePlacements(IReadOnlyList<SceneObjectPlacement> placements)
    {
        for (int i = 0; i < placements.Count; i++)
        {
            SceneObjectPlacement placement = placements[i];
            GameObject gameObject = m_workspace.Find<GameObject>(placement.objectID)
                                    ?? throw new InvalidOperationException($"GameObject '{placement.objectID}' is unavailable.");
            GameScene destination = m_workspace.Find<GameScene>(placement.sceneID)
                                    ?? throw new InvalidOperationException($"Scene '{placement.sceneID}' is unavailable.");
            if (!ReferenceEquals(gameObject.scene, destination))
            {
                m_workspace.world.MoveGameObjectToScene(gameObject, destination);
            }
        }
        for (int i = 0; i < placements.Count; i++)
        {
            SceneObjectPlacement placement = placements[i];
            GameObject gameObject = m_workspace.Find<GameObject>(placement.objectID)!;
            Transform? parent = placement.parentID is Guid parentID
                                ? (m_workspace.Find<GameObject>(parentID)
                                   ?? throw new InvalidOperationException($"Parent '{parentID}' is unavailable.")).transform
                                : null;
            gameObject.transform.SetParent(parent);
            gameObject.transform.SetSiblingIndex(int.MaxValue);
        }
        foreach (SceneObjectPlacement placement in placements.OrderBy(static value => value.siblingIndex))
        {
            m_workspace.Find<GameObject>(placement.objectID)!
                .transform.SetSiblingIndex(placement.siblingIndex);
        }
    }
}
