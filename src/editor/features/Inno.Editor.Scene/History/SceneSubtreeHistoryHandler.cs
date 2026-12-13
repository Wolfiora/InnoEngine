using System;
using System.Collections.Generic;
using Inno.Core.Logging;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

[EditorHistoryHandler(SceneHistoryKinds.SUBTREE)]
internal sealed class SceneSubtreeHistoryHandler : EditorHistoryHandler
{
    private readonly SceneSubtreeSerialization m_sceneSubtreeSerialization = new();
    private readonly EditorSceneWorkspace m_workspace;
    private readonly Logger m_log;

    internal SceneSubtreeHistoryHandler(
        EditorSceneWorkspace workspace,
        LogRouter logs
    ) {
        ArgumentNullException.ThrowIfNull(workspace);
        m_workspace = workspace;
        ArgumentNullException.ThrowIfNull(logs);
        m_log = logs.CreateLogger<SceneSubtreeHistoryHandler>();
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
            SceneSubtreeHistoryData data = Decode(change.payload.ReadBytes());
            GameScene? scene = m_workspace.Find<GameScene>(data.sceneID);
            if (scene is not { isLoaded: true, isDestroyed: false })
            {
                return new EditorHistoryAvailability($"Scene '{data.sceneID}' is no longer loaded.");
            }
            bool shouldExist = direction == EditorHistoryDirection.Undo
                               ? data.existsBefore
                               : data.existsAfter;
            GameObject? current = m_workspace.Find<GameObject>(data.rootID);
            if (!shouldExist)
            {
                return current is { isRuntimeValid: true }
                       ? new EditorHistoryAvailability()
                       : new EditorHistoryAvailability($"GameObject '{data.rootID}' is no longer available.");
            }
            if (current is { isRuntimeValid: true })
            {
                return new EditorHistoryAvailability();
            }
            if (data.parentID is Guid parentID
                && m_workspace.Find<GameObject>(parentID) is not { isRuntimeValid: true }
            ) {
                return new EditorHistoryAvailability($"Parent GameObject '{parentID}' is no longer available.");
            }
            return new EditorHistoryAvailability();
        }
        catch (Exception exception)
        {
            return new EditorHistoryAvailability($"Scene subtree history payload is invalid: {exception.Message}");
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
        try
        {
            SceneSubtreeHistoryData data = Decode(change.payload.ReadBytes());
            GameScene? scene = m_workspace.Find<GameScene>(data.sceneID);
            if (scene is not { isLoaded: true, isDestroyed: false })
            {
                return new EditorHistoryResult($"Scene '{data.sceneID}' is no longer loaded.");
            }
            bool shouldExist = direction == EditorHistoryDirection.Undo
                               ? data.existsBefore
                               : data.existsAfter;
            Guid? selected = direction == EditorHistoryDirection.Undo
                             ? data.selectedBefore
                             : data.selectedAfter;
            GameObject? root = m_workspace.Find<GameObject>(data.rootID);
            if (shouldExist && root is null)
            {
                var existing = new HashSet<GameObject>(scene.GetObjects(), ReferenceEqualityComparer.Instance);
                Transform? parent = data.parentID is Guid parentID
                                    ? m_workspace.Find<GameObject>(parentID)?.transform
                                    : null;
                try
                {
                    root = m_sceneSubtreeSerialization.Restore(
                        scene,
                        data.subtree,
                        m_workspace.serialization,
                        m_workspace.assets,
                        parent,
                        data.siblingIndex
                    );
                }
                catch (Exception exception)
                {
                    SceneHistoryCompensationResult cleanup = m_workspace.compensation.RemoveCreatedObjects(
                        scene,
                        existing,
                        $"Partial scene subtree '{data.rootID}'"
                    );
                    return cleanup.statePreserved
                           ? new EditorHistoryResult(JoinFailures(exception.Message, cleanup.message))
                           : StateIntegrityFailure(JoinFailures(exception.Message, cleanup.message));
                }
                SceneReferenceRestoreResult referenceResult = m_workspace.references.RestoreIncoming(data.incomingReferences);
                if (!referenceResult.succeeded)
                {
                    SceneHistoryCompensationResult cleanup = m_workspace.compensation.Remove(
                        root,
                        () => scene.DestroyObject(root),
                        $"Restored scene subtree '{data.rootID}'"
                    );
                    string failure = JoinFailures(referenceResult.message, cleanup.message);
                    return referenceResult.statePreserved && cleanup.statePreserved
                           ? new EditorHistoryResult(failure)
                           : StateIntegrityFailure(failure);
                }
            }
            else if (!shouldExist && root is { isRuntimeValid: true })
            {
                try
                {
                    if (!scene.DestroyObject(root))
                    {
                        return new EditorHistoryResult($"GameObject '{data.rootID}' could not be removed.");
                    }
                }
                catch (Exception exception)
                {
                    if (root.isRuntimeValid)
                    {
                        return new EditorHistoryResult(exception.Message);
                    }
                    try
                    {
                        Transform? parent = data.parentID is Guid parentID
                                            ? m_workspace.Find<GameObject>(parentID)?.transform
                                            : null;
                        _ = m_sceneSubtreeSerialization.Restore(
                            scene,
                            data.subtree,
                            m_workspace.serialization,
                            m_workspace.assets,
                            parent,
                            data.siblingIndex
                        );
                        SceneReferenceRestoreResult referenceRollback = m_workspace.references.RestoreIncoming(data.incomingReferences);
                        if (!referenceRollback.succeeded)
                        {
                            throw new InvalidOperationException(referenceRollback.message);
                        }
                    }
                    catch (Exception rollbackException)
                    {
                        return StateIntegrityFailure(
                            $"Scene subtree removal failed: {exception.Message} "
                            + $"Rollback failed: {rollbackException.Message}"
                        );
                    }
                    return new EditorHistoryResult(exception.Message);
                }
                root = null;
            }
            object? selection = selected is Guid selectionID
                                ? m_workspace.Find<EngineObject>(selectionID)
                                : null;
            try
            {
                _ = context.interactions.For(context.interactions.focusedArea, selection).Select();
            }
            catch (Exception exception)
            {
                m_log.Write(LogLevel.Error, "Scene subtree selection notification failed: {0}", [exception]);
            }
            return new EditorHistoryResult();
        }
        catch (Exception exception)
        {
            return new EditorHistoryResult(exception.Message);
        }
    }

    private string JoinFailures(
        string failure,
        string cleanup
    ) => string.IsNullOrWhiteSpace(cleanup) ? failure : $"{failure} {cleanup}";

    private SceneSubtreeHistoryData Decode(byte[] bytes)
    {
        using var reader = new SceneHistoryReader(bytes, "subtree");
        var sceneID = new Guid(reader.ReadBytes(16));
        var rootID = new Guid(reader.ReadBytes(16));
        Guid? parentID = reader.ReadOptionalGuid();
        int siblingIndex = reader.ReadInt32();
        bool existsBefore = reader.ReadBoolean();
        bool existsAfter = reader.ReadBoolean();
        byte[] subtree = reader.ReadPayload("subtree");
        SceneIncomingReferenceState[] references = reader.ReadIncomingReferences();
        Guid? selectedBefore = reader.ReadOptionalGuid();
        Guid? selectedAfter = reader.ReadOptionalGuid();
        reader.EnsureComplete();
        return new SceneSubtreeHistoryData(
            sceneID,
            rootID,
            parentID,
            siblingIndex,
            existsBefore,
            existsAfter,
            subtree,
            references,
            selectedBefore,
            selectedAfter
        );
    }
}
