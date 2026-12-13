using System;
using System.Collections.Generic;
using System.IO;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorHistoryHandler(SceneHistoryKinds.ELEMENT)]
internal sealed class SceneElementHistoryHandler : EditorHistoryHandler
{
    private readonly SceneElementSerialization m_sceneElementSerialization = new();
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
            SceneElementHistoryData data = Decode(change.payload.ReadBytes());
            GameScene? scene = m_workspace.Find<GameScene>(data.sceneID);
            if (scene is not { isLoaded: true, isDestroyed: false })
            {
                return new EditorHistoryAvailability($"Scene '{data.sceneID}' is no longer loaded.");
            }
            bool shouldExist = direction == EditorHistoryDirection.Undo
                               ? data.existsBefore
                               : data.existsAfter;
            EngineObject? current = m_workspace.Find<EngineObject>(data.elementID);
            if (!shouldExist)
            {
                return current is { isDestroyed: false }
                       ? new EditorHistoryAvailability()
                       : new EditorHistoryAvailability($"Scene element '{data.elementID}' is no longer available.");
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
                       ? new EditorHistoryAvailability()
                       : new EditorHistoryAvailability(
                           $"Scene element '{data.elementID}' no longer matches stable type '{data.type.stableID}'."
                       );
            }
            if (data.elementKind == SceneElementKind.Component
                && m_workspace.Find<GameObject>(data.ownerID) is not { isRuntimeValid: true }
            ) {
                return new EditorHistoryAvailability($"Component owner '{data.ownerID}' is no longer available.");
            }
            return new EditorHistoryAvailability();
        }
        catch (Exception exception)
        {
            return new EditorHistoryAvailability($"Scene element history payload is invalid: {exception.Message}");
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
            SceneElementHistoryData data = Decode(change.payload.ReadBytes());
            GameScene? scene = m_workspace.Find<GameScene>(data.sceneID);
            if (scene is not { isLoaded: true, isDestroyed: false })
            {
                return new EditorHistoryResult($"Scene '{data.sceneID}' is no longer loaded.");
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
                            return new EditorHistoryResult(exception.Message);
                        }
                        SceneHistoryCompensationResult cleanup = m_workspace.compensation.Remove(
                            partial,
                            () => Remove(data, scene, partial),
                            $"Partially restored scene element '{data.elementID}'"
                        );
                        return cleanup.statePreserved
                               ? new EditorHistoryResult(JoinFailures(exception.Message, cleanup.message))
                               : StateIntegrityFailure(JoinFailures(exception.Message, cleanup.message));
                    }
                }
                if (current.isDestroyed)
                {
                    return new EditorHistoryResult($"Scene element '{data.elementID}' is destroyed.");
                }
                if (restored)
                {
                    SceneReferenceRestoreResult referenceResult = m_workspace.references.RestoreIncoming(data.incomingReferences);
                    if (!referenceResult.succeeded)
                    {
                        SceneHistoryCompensationResult cleanup = m_workspace.compensation.Remove(
                            current,
                            () => Remove(data, scene, current),
                            $"Restored scene element '{data.elementID}'"
                        );
                        string failure = JoinFailures(referenceResult.message, cleanup.message);
                        return referenceResult.statePreserved && cleanup.statePreserved
                               ? new EditorHistoryResult(failure)
                               : StateIntegrityFailure(failure);
                    }
                }
                else
                {
                    byte[] rollbackState = m_sceneElementSerialization.CaptureState(
                        current,
                        m_workspace.serialization,
                        m_workspace.assets
                    );
                    int rollbackIndex = GetIndex(data, scene, current);
                    SceneReferenceRollbackState[] rollbackReferences = m_workspace.references.CaptureCurrent(data.incomingReferences);
                    try
                    {
                        if (state.Length > 0)
                        {
                            m_sceneElementSerialization.RestoreState(
                                current,
                                state,
                                m_workspace.serialization,
                                m_workspace.assets
                            );
                        }
                        SetIndex(data, scene, current, index);
                        SceneReferenceRestoreResult referenceResult = m_workspace.references.RestoreIncoming(data.incomingReferences);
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
                byte[] rollbackState = m_sceneElementSerialization.CaptureState(
                    current,
                    m_workspace.serialization,
                    m_workspace.assets
                );
                int rollbackIndex = GetIndex(data, scene, current);
                SceneReferenceRollbackState[] rollbackReferences = m_workspace.references.CaptureCurrent(data.incomingReferences);
                try
                {
                    if (!Remove(data, scene, current))
                    {
                        return new EditorHistoryResult($"Scene element '{data.elementID}' could not be removed.");
                    }
                }
                catch (Exception exception)
                {
                    EngineObject? remaining = m_workspace.Find<EngineObject>(data.elementID);
                    if (remaining is { isDestroyed: false })
                    {
                        return new EditorHistoryResult(exception.Message);
                    }
                    try
                    {
                        EngineObject restored = Restore(data, scene, rollbackIndex, rollbackState);
                            SceneReferenceRestoreResult references = m_workspace.references.RestoreCurrent(rollbackReferences);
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
                    return new EditorHistoryResult(exception.Message);
                }
            }
            return new EditorHistoryResult();
        }
        catch (Exception exception)
        {
            return new EditorHistoryResult(exception.Message);
        }
    }

    private EngineObject Restore(
        SceneElementHistoryData data,
        GameScene scene,
        int index,
        byte[] state
    ) => data.elementKind switch
    {
        SceneElementKind.Component => m_sceneElementSerialization.RestoreComponent(
            m_workspace.Find<GameObject>(data.ownerID)
            ?? throw new InvalidOperationException($"Component owner '{data.ownerID}' is unavailable."),
            data.type,
            data.elementID,
            index,
            state,
            m_workspace.serialization,
            m_workspace.assets
        ),
        SceneElementKind.System => m_sceneElementSerialization.RestoreSystem(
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
            m_sceneElementSerialization.RestoreState(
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
        SceneReferenceRestoreResult referenceResult = m_workspace.references.RestoreCurrent(rollbackReferences);
        if (!referenceResult.succeeded)
        {
            failures.Add($"reference rollback: {referenceResult.message}");
        }
        return failures.Count == 0
               ? new EditorHistoryResult(failure)
               : StateIntegrityFailure(
                   $"Scene element transition failed: {failure} Rollback failed: {string.Join("; ", failures)}"
               );
    }

    private void SetIndex(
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

    private int GetIndex(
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

    private string JoinFailures(
        string failure,
        string cleanup
    ) => string.IsNullOrWhiteSpace(cleanup) ? failure : $"{failure} {cleanup}";

    private bool Remove(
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

    private SceneElementHistoryData Decode(byte[] bytes)
    {
        using var reader = new SceneHistoryReader(bytes, "element");
        SceneElementKind elementKind = (SceneElementKind)reader.ReadByte();
        if (!Enum.IsDefined(elementKind))
        {
            throw new InvalidDataException($"Unknown scene element history kind '{elementKind}'.");
        }
        var sceneID = new Guid(reader.ReadBytes(16));
        var ownerID = new Guid(reader.ReadBytes(16));
        var elementID = new Guid(reader.ReadBytes(16));
        var type = new TypeRef(new Guid(reader.ReadBytes(16)));
        int beforeIndex = reader.ReadInt32();
        int afterIndex = reader.ReadInt32();
        bool existsBefore = reader.ReadBoolean();
        bool existsAfter = reader.ReadBoolean();
        byte[] beforeState = reader.ReadPayload("before state");
        byte[] afterState = reader.ReadPayload("after state");
        SceneIncomingReferenceState[] references = reader.ReadIncomingReferences();
        reader.EnsureComplete();
        return new SceneElementHistoryData(
            elementKind,
            sceneID,
            ownerID,
            elementID,
            type,
            beforeIndex,
            afterIndex,
            existsBefore,
            existsAfter,
            beforeState,
            afterState,
            references
        );
    }
}
