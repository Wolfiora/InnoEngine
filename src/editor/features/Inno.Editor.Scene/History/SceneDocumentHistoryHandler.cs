using System;
using Inno.Core.Logging;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorHistoryHandler(SceneHistoryKinds.DOCUMENT)]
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
    protected override void Validate(EditorHistoryChange change) => _ = Decode(change.payload.ReadBytes());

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
            SceneDocumentHistoryData data = Decode(change.payload.ReadBytes());
            bool shouldExist = direction == EditorHistoryDirection.Undo
                               ? data.existsBefore
                               : data.existsAfter;
            GameScene? current = m_workspace.Find<GameScene>(data.snapshot.sceneID);
            if (shouldExist)
            {
                return current is null || current is { isLoaded: true, isDestroyed: false }
                       ? new EditorHistoryAvailability()
                       : new EditorHistoryAvailability(
                           $"Scene '{data.snapshot.sceneID}' exists but is not a live loaded scene."
                       );
            }
            if (current is not { isLoaded: true, isDestroyed: false })
            {
                return new EditorHistoryAvailability($"Scene '{data.snapshot.sceneID}' is no longer loaded.");
            }
            return new EditorHistoryAvailability();
        }
        catch (Exception exception)
        {
            return new EditorHistoryAvailability($"Scene document history payload is invalid: {exception.Message}");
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
            data = Decode(change.payload.ReadBytes());
        }
        catch (Exception exception)
        {
            return new EditorHistoryResult(exception.Message);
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
                    return new EditorHistoryResult(
                        $"Scene '{data.snapshot.sceneID}' cannot be restored over an invalid live object."
                    );
                }
            }
            else if (current is not null)
            {
                if (!m_workspace.CloseDocumentForHistory(current))
                {
                    return new EditorHistoryResult($"Scene '{data.snapshot.sceneID}' could not be closed.");
                }
                mutation = DocumentMutation.Closed;
            }

            m_workspace.RestoreActiveScene(active);
        }
        catch (Exception exception)
        {
            try
            {
                RollbackDocument(data.snapshot.sceneID, mutation, original);
                m_workspace.RestoreActiveScene(originalActive);
            }
            catch (Exception rollbackException)
            {
                return StateIntegrityFailure(
                    $"Scene document transition failed: {exception.Message} "
                    + $"Rollback failed: {rollbackException.Message}"
                );
            }
            return new EditorHistoryResult(exception.Message);
        }

        try
        {
            m_workspace.RestoreSelection(selected);
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Scene document selection notification failed: {0}", [exception]);
        }
        return new EditorHistoryResult();
    }

    private void RollbackDocument(
        Guid sceneID,
        DocumentMutation mutation,
        EditorSceneWorkspace.SceneDocumentSnapshot? original
    ) {
        if (mutation == DocumentMutation.Restored)
        {
            GameScene? restored = m_workspace.Find<GameScene>(sceneID);
            if (restored is { isLoaded: true, isDestroyed: false }
                && !m_workspace.CloseDocumentForHistory(restored)
            ) {
                throw new InvalidOperationException($"Restored scene '{sceneID}' could not be removed.");
            }
        }
        else if (mutation == DocumentMutation.Closed)
        {
            _ = m_workspace.RestoreDocumentSnapshot(
                original ?? throw new InvalidOperationException("The original scene document snapshot is missing.")
            );
        }
    }

    private SceneDocumentHistoryData Decode(byte[] bytes)
    {
        using var reader = new SceneHistoryReader(bytes, "document");
        bool existsBefore = reader.ReadBoolean();
        bool existsAfter = reader.ReadBoolean();
        Guid? activeBefore = reader.ReadOptionalGuid();
        Guid? activeAfter = reader.ReadOptionalGuid();
        Guid? selectedBefore = reader.ReadOptionalGuid();
        Guid? selectedAfter = reader.ReadOptionalGuid();
        EditorSceneWorkspace.SceneDocumentSnapshot snapshot = ReadSnapshot(reader);
        reader.EnsureComplete();
        return new SceneDocumentHistoryData(
            existsBefore,
            existsAfter,
            snapshot,
            activeBefore,
            activeAfter,
            selectedBefore,
            selectedAfter
        );
    }

    private EditorSceneWorkspace.SceneDocumentSnapshot ReadSnapshot(SceneHistoryReader reader)
    {
        var sceneID = new Guid(reader.ReadBytes(16));
        byte[] payload = reader.ReadPayload("scene");
        string sourcePath = reader.ReadString();
        var sourceAssetID = new Guid(reader.ReadBytes(16));
        byte[] savedHash = reader.ReadPayload("saved hash");
        bool isDirty = reader.ReadBoolean();
        int sceneIndex = reader.ReadInt32();
        return new EditorSceneWorkspace.SceneDocumentSnapshot(
            sceneID,
            payload,
            sourcePath,
            sourceAssetID,
            savedHash,
            isDirty,
            sceneIndex
        );
    }

    private enum DocumentMutation
    {
        None,
        Restored,
        Closed
    }
}
