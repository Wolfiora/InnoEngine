using System;
using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorHistoryHandler(SceneHistoryKinds.C_ELEMENT)]
internal sealed class SceneElementHistoryHandler : EditorHistoryHandler
{
    private readonly EditorSceneWorkspace m_workspace;

    internal SceneElementHistoryHandler(EditorSceneWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        m_workspace = workspace;
    }

    /// <summary>
    /// Validates the neutral protocol independently of the current target state.
    /// </summary>
    /// <param name="change">
    /// The borrowed history payload.
    /// </param>
    protected override void Validate(EditorHistoryChange change)
        => _ = SceneElementHistoryData.Decode(change.payload.ReadBytes());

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
            SceneElementHistoryData data = SceneElementHistoryData.Decode(change.payload.ReadBytes());
            GameScene? scene = m_workspace.Find<GameScene>(data.sceneID);
            if (scene is not { isLoaded: true, isDestroyed: false })
            {
                return EditorHistoryAvailability.Unavailable($"Scene '{data.sceneID}' is no longer loaded.");
            }
            bool shouldExist = direction == EditorHistoryDirection.Undo
                               ? data.existsBefore
                               : data.existsAfter;
            EngineObject? current = m_workspace.Find<EngineObject>(data.elementID);
            if (!shouldExist)
            {
                return current is { isDestroyed: false }
                       ? EditorHistoryAvailability.Available()
                       : EditorHistoryAvailability.Unavailable(
                           $"Scene element '{data.elementID}' is no longer available."
                       );
            }
            if (current is { isDestroyed: false })
            {
                TypeRef typeRef = data.type;
                bool typeMatches = current switch
                {
                    MissingGameComponent missing => missing.missingType.stableID == typeRef.stableID,
                    MissingGameSystem missing => missing.missingType.stableID == typeRef.stableID,
                    _ => m_workspace.types.TryResolve(typeRef, out Type? resolvedType) && current.GetType() == resolvedType
                };
                bool kindMatches = data.elementKind switch
                {
                    SceneElementKind.Component => current is GameComponent,
                    SceneElementKind.System => current is GameSystem,
                    _ => false
                };
                return typeMatches && kindMatches
                       ? EditorHistoryAvailability.Available()
                       : EditorHistoryAvailability.Unavailable(
                           $"Scene element '{data.elementID}' no longer matches stable type '{data.type.stableID}'."
                       );
            }
            if (data.elementKind == SceneElementKind.Component
                && m_workspace.Find<GameObject>(data.ownerID) is not { isRuntimeValid: true }
            ) {
                return EditorHistoryAvailability.Unavailable(
                    $"Component owner '{data.ownerID}' is no longer available."
                );
            }
            return EditorHistoryAvailability.Available();
        }
        catch (Exception exception)
        {
            return EditorHistoryAvailability.Unavailable($"Scene element history payload is invalid: {exception.Message}");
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
            SceneElementHistoryData data = SceneElementHistoryData.Decode(change.payload.ReadBytes());
            GameScene? scene = m_workspace.Find<GameScene>(data.sceneID);
            if (scene is not { isLoaded: true, isDestroyed: false })
            {
                return EditorHistoryResult.Failure($"Scene '{data.sceneID}' is no longer loaded.");
            }
            bool shouldExist = direction == EditorHistoryDirection.Undo
                               ? data.existsBefore
                               : data.existsAfter;
            int index = direction == EditorHistoryDirection.Undo ? data.beforeIndex : data.afterIndex;
            byte[] state = direction == EditorHistoryDirection.Undo ? data.beforeState : data.afterState;
            EngineObject? current = m_workspace.Find<EngineObject>(data.elementID);
            if (shouldExist)
            {
                bool restored = current is null;
                if (current is null)
                {
                    try
                    {
                        current = Restore(data, scene, index, state);
                    }
                    catch (Exception exception)
                    {
                        EngineObject? partial = m_workspace.Find<EngineObject>(data.elementID);
                        if (partial is null || partial.isDestroyed)
                        {
                            return EditorHistoryResult.Failure(exception.Message);
                        }
                        SceneHistoryCompensationResult cleanup = SceneHistoryCompensation.Remove(
                            partial,
                            () => Remove(data, scene, partial),
                            $"Partially restored scene element '{data.elementID}'",
                            m_workspace
                        );
                        return cleanup.statePreserved
                               ? EditorHistoryResult.Failure(JoinFailures(exception.Message, cleanup.message))
                               : StateIntegrityFailure(JoinFailures(exception.Message, cleanup.message));
                    }
                }
                if (current.isDestroyed)
                {
                    return EditorHistoryResult.Failure($"Scene element '{data.elementID}' is destroyed.");
                }
                if (restored)
                {
                    SceneReferenceRestoreResult referenceResult = SceneReferenceIndex.RestoreIncoming(data.incomingReferences, m_workspace);
                    if (!referenceResult.succeeded)
                    {
                        SceneHistoryCompensationResult cleanup = SceneHistoryCompensation.Remove(
                            current,
                            () => Remove(data, scene, current),
                            $"Restored scene element '{data.elementID}'",
                            m_workspace
                        );
                        string failure = JoinFailures(referenceResult.message, cleanup.message);
                        return referenceResult.statePreserved && cleanup.statePreserved
                               ? EditorHistoryResult.Failure(failure)
                               : StateIntegrityFailure(failure);
                    }
                }
                else
                {
                    byte[] rollbackState = SceneElementSerialization.CaptureState(
                        current,
                        m_workspace.serialization,
                        m_workspace.assets
                    );
                    int rollbackIndex = GetIndex(data, scene, current);
                    SceneReferenceRollbackState[] rollbackReferences = SceneReferenceIndex.CaptureCurrent(
                        data.incomingReferences,
                        m_workspace
                    );
                    try
                    {
                        if (state.Length > 0)
                        {
                            SceneElementSerialization.RestoreState(
                                current,
                                state,
                                m_workspace.serialization,
                                m_workspace.assets
                            );
                        }
                        SetIndex(data, scene, current, index);
                        SceneReferenceRestoreResult referenceResult = SceneReferenceIndex.RestoreIncoming(
                            data.incomingReferences,
                            m_workspace
                        );
                        if (!referenceResult.succeeded)
                        {
                            return RollbackExisting(
                                data,
                                scene,
                                current,
                                rollbackState,
                                rollbackIndex,
                                rollbackReferences,
                                referenceResult.message
                            );
                        }
                    }
                    catch (Exception exception)
                    {
                        return RollbackExisting(
                            data,
                            scene,
                            current,
                            rollbackState,
                            rollbackIndex,
                            rollbackReferences,
                            exception.Message
                        );
                    }
                }
            }
            else if (current is not null)
            {
                byte[] rollbackState = SceneElementSerialization.CaptureState(
                    current,
                    m_workspace.serialization,
                    m_workspace.assets
                );
                int rollbackIndex = GetIndex(data, scene, current);
                SceneReferenceRollbackState[] rollbackReferences = SceneReferenceIndex.CaptureCurrent(data.incomingReferences, m_workspace);
                try
                {
                    if (!Remove(data, scene, current))
                    {
                        return EditorHistoryResult.Failure($"Scene element '{data.elementID}' could not be removed.");
                    }
                }
                catch (Exception exception)
                {
                    EngineObject? remaining = m_workspace.Find<EngineObject>(data.elementID);
                    if (remaining is { isDestroyed: false })
                    {
                        return EditorHistoryResult.Failure(exception.Message);
                    }
                    try
                    {
                        EngineObject restored = Restore(data, scene, rollbackIndex, rollbackState);
                            SceneReferenceRestoreResult references = SceneReferenceIndex.RestoreCurrent(rollbackReferences, m_workspace);
                        if (!references.succeeded)
                        {
                            throw new InvalidOperationException(references.message);
                        }
                        _ = restored;
                    }
                    catch (Exception rollbackException)
                    {
                        return StateIntegrityFailure(
                            $"Scene element removal failed: {exception.Message} "
                            + $"Rollback failed: {rollbackException.Message}"
                        );
                    }
                    return EditorHistoryResult.Failure(exception.Message);
                }
            }
            return EditorHistoryResult.Success();
        }
        catch (Exception exception)
        {
            return EditorHistoryResult.Failure(exception.Message);
        }
    }

    private EngineObject Restore(
        SceneElementHistoryData data,
        GameScene scene,
        int index,
        byte[] state
    ) => data.elementKind switch
    {
        SceneElementKind.Component => SceneElementSerialization.RestoreComponent(
            m_workspace.Find<GameObject>(data.ownerID)
            ?? throw new InvalidOperationException($"Component owner '{data.ownerID}' is unavailable."),
            data.type,
            data.elementID,
            index,
            state,
            m_workspace.serialization,
            m_workspace.assets
        ),
        SceneElementKind.System => SceneElementSerialization.RestoreSystem(
            scene,
            data.type,
            data.elementID,
            index,
            state,
            m_workspace.serialization,
            m_workspace.assets
        ),
        _ => throw new InvalidOperationException($"Unsupported scene element kind '{data.elementKind}'.")
    };

    private EditorHistoryResult RollbackExisting(
        SceneElementHistoryData data,
        GameScene scene,
        EngineObject current,
        byte[] rollbackState,
        int rollbackIndex,
        IReadOnlyList<SceneReferenceRollbackState> rollbackReferences,
        string failure
    ) {
        List<string> failures = [];
        try
        {
            SceneElementSerialization.RestoreState(
                current,
                rollbackState,
                m_workspace.serialization,
                m_workspace.assets
            );
        }
        catch (Exception exception)
        {
            failures.Add($"property rollback: {exception.Message}");
        }
        try
        {
            SetIndex(data, scene, current, rollbackIndex);
        }
        catch (Exception exception)
        {
            failures.Add($"index rollback: {exception.Message}");
        }
        SceneReferenceRestoreResult referenceResult = SceneReferenceIndex.RestoreCurrent(
            rollbackReferences,
            m_workspace
        );
        if (!referenceResult.succeeded)
        {
            failures.Add($"reference rollback: {referenceResult.message}");
        }
        return failures.Count == 0
               ? EditorHistoryResult.Failure(failure)
               : StateIntegrityFailure(
                   $"Scene element transition failed: {failure} Rollback failed: {string.Join("; ", failures)}"
               );
    }

    private static bool Remove(
        SceneElementHistoryData data,
        GameScene scene,
        EngineObject current
    ) => data.elementKind switch
    {
        SceneElementKind.Component when current is GameComponent component =>
            component.gameObject.RemoveComponent(component),
        SceneElementKind.System when current is GameSystem system => scene.RemoveSystem(system),
        _ => false
    };

    private static void SetIndex(
        SceneElementHistoryData data,
        GameScene scene,
        EngineObject current,
        int index
    ) {
        if (data.elementKind == SceneElementKind.Component && current is GameComponent component)
        {
            component.gameObject.SetComponentIndex(component, index);
        }
        else if (data.elementKind == SceneElementKind.System && current is GameSystem system)
        {
            scene.SetSystemIndex(system, index);
        }
    }

    private static int GetIndex(
        SceneElementHistoryData data,
        GameScene scene,
        EngineObject current
    ) => data.elementKind switch
    {
        SceneElementKind.Component when current is GameComponent component =>
            component.gameObject.GetComponentIndex(component),
        SceneElementKind.System when current is GameSystem system => scene.GetSystemIndex(system),
        _ => throw new InvalidOperationException(
            $"Scene element '{data.elementID}' does not match history kind '{data.elementKind}'."
        )
    };

    private static string JoinFailures(
        string failure,
        string cleanup
    ) => string.IsNullOrWhiteSpace(cleanup) ? failure : $"{failure} {cleanup}";
}
