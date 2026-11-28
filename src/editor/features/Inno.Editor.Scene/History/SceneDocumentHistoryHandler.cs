using System;
using Inno.Core.Logging;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorHistoryHandler(SceneHistoryKinds.C_DOCUMENT)]
internal sealed class SceneDocumentHistoryHandler : EditorHistoryHandler
{
    private readonly Logger m_log;
    private readonly EditorSceneWorkspace m_workspace;

    internal SceneDocumentHistoryHandler(
        EditorSceneWorkspace workspace,
        LogRouter logs
    ) {
        ArgumentNullException.ThrowIfNull(workspace);
        m_workspace = workspace;
        ArgumentNullException.ThrowIfNull(logs);
        m_log = logs.CreateLogger<SceneDocumentHistoryHandler>();
    }

    /// <summary>
    /// Validates the neutral protocol independently of the current target state.
    /// </summary>
    /// <param name="change">
    /// The borrowed history payload.
    /// </param>
    protected override void Validate(EditorHistoryChange change)
        => _ = SceneDocumentHistoryData.Decode(change.payload.ReadBytes());

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <param name="change">
    /// The neutral change payload to query or apply.
    /// </param>
    /// <param name="direction">
    /// The history direction that determines which state is applied.
    /// </param>
    /// <returns>
    /// The validated editor history availability that represents the completed operation.
    /// </returns>
    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        try
        {
            SceneDocumentHistoryData data = SceneDocumentHistoryData.Decode(change.payload.ReadBytes());
            bool shouldExist = direction == EditorHistoryDirection.Undo
                               ? data.existsBefore
                               : data.existsAfter;
            GameScene? current = m_workspace.Find<GameScene>(data.snapshot.sceneID);
            if (shouldExist)
            {
                return current is null || current is { isLoaded: true, isDestroyed: false }
                       ? EditorHistoryAvailability.Available()
                       : EditorHistoryAvailability.Unavailable(
                           $"Scene '{data.snapshot.sceneID}' exists but is not a live loaded scene."
                       );
            }
            if (current is not { isLoaded: true, isDestroyed: false })
            {
                return EditorHistoryAvailability.Unavailable($"Scene '{data.snapshot.sceneID}' is no longer loaded.");
            }
            return EditorHistoryAvailability.Available();
        }
        catch (Exception exception)
        {
            return EditorHistoryAvailability.Unavailable(
                $"Scene document history payload is invalid: {exception.Message}"
            );
        }
    }

    /// <summary>
    /// Applies a validated change atomically at the caller-controlled commit point.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <param name="change">
    /// The neutral change payload to query or apply.
    /// </param>
    /// <param name="direction">
    /// The history direction that determines which state is applied.
    /// </param>
    /// <returns>
    /// The validated editor history result that represents the completed operation.
    /// </returns>
    protected override EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        SceneDocumentHistoryData data;
        try
        {
            data = SceneDocumentHistoryData.Decode(change.payload.ReadBytes());
        }
        catch (Exception exception)
        {
            return EditorHistoryResult.Failure(exception.Message);
        }

        bool shouldExist = direction == EditorHistoryDirection.Undo
                           ? data.existsBefore
                           : data.existsAfter;
        Guid? active = direction == EditorHistoryDirection.Undo
                       ? data.activeBefore
                       : data.activeAfter;
        Guid? selected = direction == EditorHistoryDirection.Undo
                         ? data.selectedBefore
                         : data.selectedAfter;
        GameScene? current = m_workspace.Find<GameScene>(data.snapshot.sceneID);
        bool existed = current is { isLoaded: true, isDestroyed: false };
        EditorSceneWorkspace.SceneDocumentSnapshot? original = existed
                                                               ? m_workspace.CaptureDocumentSnapshot(current!)
                                                               : null;
        Guid? originalActive = m_workspace.activeScene?.identity.persistentID;
        DocumentMutation mutation = DocumentMutation.None;

        try
        {
            if (shouldExist)
            {
                if (current is null)
                {
                    current = m_workspace.RestoreDocumentSnapshot(data.snapshot);
                    mutation = DocumentMutation.Restored;
                }
                else if (current is not { isLoaded: true, isDestroyed: false })
                {
                    return EditorHistoryResult.Failure(
                        $"Scene '{data.snapshot.sceneID}' cannot be restored over an invalid live object."
                    );
                }
            }
            else if (current is not null)
            {
                if (!m_workspace.CloseDocumentForHistory(current))
                {
                    return EditorHistoryResult.Failure($"Scene '{data.snapshot.sceneID}' could not be closed.");
                }
                mutation = DocumentMutation.Closed;
            }

            m_workspace.RestoreActiveScene(active);
        }
        catch (Exception exception)
        {
            try
            {
                RollbackDocument(m_workspace, data.snapshot.sceneID, mutation, original);
                m_workspace.RestoreActiveScene(originalActive);
            }
            catch (Exception rollbackException)
            {
                return StateIntegrityFailure(
                    $"Scene document transition failed: {exception.Message} "
                    + $"Rollback failed: {rollbackException.Message}"
                );
            }
            return EditorHistoryResult.Failure(exception.Message);
        }

        try
        {
            m_workspace.RestoreSelection(selected);
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Scene document selection notification failed: {0}", [exception]);
        }
        return EditorHistoryResult.Success();
    }

    private static void RollbackDocument(
        EditorSceneWorkspace workspace,
        Guid sceneID,
        DocumentMutation mutation,
        EditorSceneWorkspace.SceneDocumentSnapshot? original
    ) {
        if (mutation == DocumentMutation.Restored)
        {
            GameScene? restored = workspace.Find<GameScene>(sceneID);
            if (restored is { isLoaded: true, isDestroyed: false }
                && !workspace.CloseDocumentForHistory(restored)
            ) {
                throw new InvalidOperationException($"Restored scene '{sceneID}' could not be removed.");
            }
        }
        else if (mutation == DocumentMutation.Closed)
        {
            _ = workspace.RestoreDocumentSnapshot(
                original ?? throw new InvalidOperationException("The original scene document snapshot is missing.")
            );
        }
    }

    private enum DocumentMutation
    {
        None,
        Restored,
        Closed
    }
}
