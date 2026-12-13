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
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private readonly SceneElementSerialization m_sceneElementSerialization = new();

    /// <summary>
    /// Adds one component and records its identity, stable type, index, and persistent properties.
    /// </summary>
    /// <param name="owner">
    /// The live GameObject receiving the component.
    /// </param>
    /// <param name="componentType">
    /// The concrete component type to create.
    /// </param>
    /// <param name="historyName">
    /// An optional user-facing history entry name.
    /// </param>
    /// <returns>
    /// The newly attached component.
    /// </returns>
    public GameComponent AddComponent(
        GameObject owner,
        Type componentType,
        string? historyName = null
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(componentType);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(owner.scene);
        return RecordNewComponent(owner, owner.AddComponent(componentType), historyName ?? $"Add {componentType.Name}");
    }

    /// <summary>
    /// Removes the component from its scene owner and records a reversible serialized history change.
    /// </summary>
    /// <param name="component">
    /// The attached non-Transform component to remove.
    /// </param>
    /// <param name="historyName">
    /// An optional user-facing history entry name.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the component was removed and recorded.
    /// </returns>
    public bool RemoveComponent(
        GameComponent component,
        string? historyName = null
    ) {
        ArgumentNullException.ThrowIfNull(component);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        if (component.isDestroyed)
        {
            return false;
        }
        m_workspace.EnsureEditable(component.gameObject.scene);
        GameObject owner = component.gameObject;
        GameScene scene = owner.scene;
        TypeRef typeRef = GetElementType(component);
        byte[] state = m_sceneElementSerialization.CaptureState(component, m_workspace.serialization, m_workspace.assets);
        SceneIncomingReferenceState[] incoming = m_workspace.references.CaptureIncoming(component, scene);
        int index = owner.GetComponentIndex(component);
        Guid componentID = component.identity.persistentID;
        Type componentType = component.GetType();
        try
        {
            if (!owner.RemoveComponent(component))
            {
                return false;
            }
            RecordElement(
                historyName ?? $"Remove {componentType.Name}",
                new SceneElementHistoryData(
                    SceneElementKind.Component,
                    scene.identity.persistentID,
                    owner.identity.persistentID,
                    componentID,
                    typeRef,
                    beforeIndex: index,
                    afterIndex: -1,
                    existsBefore: true,
                    existsAfter: false,
                    beforeState: state,
                    afterState: [],
                    incoming
                )
            );
        }
        catch (Exception exception)
        {
            if (m_workspace.Find<GameComponent>(componentID) is not null)
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
            }

            RollbackAndRethrow(exception, () =>
            {
                GameComponent restored = m_sceneElementSerialization.RestoreComponent(
                    owner,
                    typeRef,
                    componentID,
                    index,
                    state,
                    m_workspace.serialization,
                    m_workspace.assets
                );
                RequireElementRestore(restored, state);
                RequireReferenceRestore(m_workspace.references.RestoreIncoming(incoming));
            });
        }

        return true;
    }

    /// <summary>
    /// Resets one component and records its compact property state before and after Reset.
    /// </summary>
    /// <param name="component">
    /// The attached component to reset.
    /// </param>
    /// <param name="historyName">
    /// An optional user-facing history entry name.
    /// </param>
    public void ResetComponent(
        GameComponent component,
        string? historyName = null
    ) {
        ArgumentNullException.ThrowIfNull(component);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(component.gameObject.scene);
        GameObject owner = component.gameObject;
        byte[] before = m_sceneElementSerialization.CaptureState(component, m_workspace.serialization, m_workspace.assets);
        byte[] after;
        try
        {
            owner.ResetComponent(component);
            after = m_sceneElementSerialization.CaptureState(component, m_workspace.serialization, m_workspace.assets);
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () => RequireElementRestore(component, before));
            throw;
        }

        if (before.AsSpan().SequenceEqual(after))
        {
            return;
        }
        int index = owner.GetComponentIndex(component);
        RecordWithRollback(
            () => RecordElement(
                historyName ?? $"Reset {component.GetType().Name}",
                new SceneElementHistoryData(
                    SceneElementKind.Component,
                    owner.scene.identity.persistentID,
                    owner.identity.persistentID,
                    component.identity.persistentID,
                    GetElementType(component),
                    index,
                    index,
                    existsBefore: true,
                    existsAfter: true,
                    before,
                    after,
                    incomingReferences: []
                )
            ),
            () => RequireElementRestore(component, before)
        );
    }

    /// <summary>
    /// Moves an attached component and records only its two attachment indices.
    /// </summary>
    /// <param name="component">
    /// The attached component to move, including the mandatory Transform.
    /// </param>
    /// <param name="componentIndex">
    /// The requested attachment index.
    /// </param>
    /// <param name="historyName">
    /// The user-facing history entry name.
    /// </param>
    public void SetComponentIndex(
        GameComponent component,
        int componentIndex,
        string historyName = "Move Component"
    ) {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentException.ThrowIfNullOrWhiteSpace(historyName);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(component.gameObject.scene);
        GameObject owner = component.gameObject;
        int beforeIndex = owner.GetComponentIndex(component);
        int afterIndex;
        try
        {
            owner.SetComponentIndex(component, componentIndex);
            afterIndex = owner.GetComponentIndex(component);
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () => owner.SetComponentIndex(component, beforeIndex));
            throw;
        }

        if (beforeIndex == afterIndex)
        {
            return;
        }
        RecordWithRollback(
            () => RecordElement(
                historyName,
                new SceneElementHistoryData(
                    SceneElementKind.Component,
                    owner.scene.identity.persistentID,
                    owner.identity.persistentID,
                    component.identity.persistentID,
                    GetElementType(component),
                    beforeIndex,
                    afterIndex,
                    existsBefore: true,
                    existsAfter: true,
                    beforeState: [],
                    afterState: [],
                    incomingReferences: []
                )
            ),
            () => owner.SetComponentIndex(component, beforeIndex)
        );
    }

    /// <summary>
    /// Adds one scene system and records its identity, stable type, index, and persistent properties.
    /// </summary>
    /// <param name="scene">
    /// The loaded scene receiving the system.
    /// </param>
    /// <param name="systemType">
    /// The concrete system type to create.
    /// </param>
    /// <param name="historyName">
    /// An optional user-facing history entry name.
    /// </param>
    /// <returns>
    /// The newly registered system.
    /// </returns>
    public GameSystem AddSystem(
        GameScene scene,
        Type systemType,
        string? historyName = null
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(systemType);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(scene);
        return RecordNewSystem(scene, scene.AddSystem(systemType), historyName ?? $"Add {systemType.Name}");
    }

    /// <summary>
    /// Removes the system from its scene and records a reversible serialized history change.
    /// </summary>
    /// <param name="system">
    /// The registered system to remove.
    /// </param>
    /// <param name="historyName">
    /// An optional user-facing history entry name.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the system was removed and recorded.
    /// </returns>
    public bool RemoveSystem(
        GameSystem system,
        string? historyName = null
    ) {
        ArgumentNullException.ThrowIfNull(system);
        if (system.isDestroyed)
        {
            return false;
        }
        GameScene scene = ResolveOwnerScene(system);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(scene);
        if (system.isDestroyed)
        {
            return false;
        }
        byte[] state = m_sceneElementSerialization.CaptureState(system, m_workspace.serialization, m_workspace.assets);
        SceneIncomingReferenceState[] incoming = m_workspace.references.CaptureIncoming(system, scene);
        int index = scene.GetSystemIndex(system);
        Guid systemID = system.identity.persistentID;
        TypeRef typeRef = GetElementType(system);
        Type systemType = system.GetType();
        try
        {
            if (!scene.RemoveSystem(system))
            {
                return false;
            }
            RecordElement(
                historyName ?? $"Remove {systemType.Name}",
                new SceneElementHistoryData(
                    SceneElementKind.System,
                    scene.identity.persistentID,
                    Guid.Empty,
                    systemID,
                    typeRef,
                    beforeIndex: index,
                    afterIndex: -1,
                    existsBefore: true,
                    existsAfter: false,
                    beforeState: state,
                    afterState: [],
                    incoming
                )
            );
        }
        catch (Exception exception)
        {
            if (m_workspace.Find<GameSystem>(systemID) is not null)
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
            }

            RollbackAndRethrow(exception, () =>
            {
                GameSystem restored = m_sceneElementSerialization.RestoreSystem(
                    scene,
                    typeRef,
                    systemID,
                    index,
                    state,
                    m_workspace.serialization,
                    m_workspace.assets
                );
                RequireElementRestore(restored, state);
                RequireReferenceRestore(m_workspace.references.RestoreIncoming(incoming));
            });
        }

        return true;
    }

    /// <summary>
    /// Resets one scene system and records its compact property state before and after Reset.
    /// </summary>
    /// <param name="system">
    /// The registered system to reset.
    /// </param>
    /// <param name="historyName">
    /// An optional user-facing history entry name.
    /// </param>
    public void ResetSystem(
        GameSystem system,
        string? historyName = null
    ) {
        ArgumentNullException.ThrowIfNull(system);
        GameScene scene = ResolveOwnerScene(system);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(scene);
        byte[] before = m_sceneElementSerialization.CaptureState(system, m_workspace.serialization, m_workspace.assets);
        byte[] after;
        try
        {
            scene.ResetSystem(system);
            after = m_sceneElementSerialization.CaptureState(system, m_workspace.serialization, m_workspace.assets);
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () => RequireElementRestore(system, before));
            throw;
        }

        if (before.AsSpan().SequenceEqual(after))
        {
            return;
        }
        int index = scene.GetSystemIndex(system);
        RecordWithRollback(
            () => RecordElement(
                historyName ?? $"Reset {system.GetType().Name}",
                new SceneElementHistoryData(
                    SceneElementKind.System,
                    scene.identity.persistentID,
                    Guid.Empty,
                    system.identity.persistentID,
                    GetElementType(system),
                    index,
                    index,
                    existsBefore: true,
                    existsAfter: true,
                    before,
                    after,
                    incomingReferences: []
                )
            ),
            () => RequireElementRestore(system, before)
        );
    }

    /// <summary>
    /// Moves a registered system and records only its two display indices.
    /// </summary>
    /// <param name="scene">
    /// The scene currently owning the system.
    /// </param>
    /// <param name="system">
    /// The registered system to move.
    /// </param>
    /// <param name="systemIndex">
    /// The requested display index.
    /// </param>
    /// <param name="historyName">
    /// The user-facing history entry name.
    /// </param>
    public void SetSystemIndex(
        GameScene scene,
        GameSystem system,
        int systemIndex,
        string historyName = "Move System"
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(system);
        ArgumentException.ThrowIfNullOrWhiteSpace(historyName);
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(scene);
        int beforeIndex = scene.GetSystemIndex(system);
        int afterIndex;
        try
        {
            scene.SetSystemIndex(system, systemIndex);
            afterIndex = scene.GetSystemIndex(system);
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () => scene.SetSystemIndex(system, beforeIndex));
            throw;
        }

        if (beforeIndex == afterIndex)
        {
            return;
        }
        RecordWithRollback(
            () => RecordElement(
                historyName,
                new SceneElementHistoryData(
                    SceneElementKind.System,
                    scene.identity.persistentID,
                    Guid.Empty,
                    system.identity.persistentID,
                    GetElementType(system),
                    beforeIndex,
                    afterIndex,
                    existsBefore: true,
                    existsAfter: true,
                    beforeState: [],
                    afterState: [],
                    incomingReferences: []
                )
            ),
            () => scene.SetSystemIndex(system, beforeIndex)
        );
    }

    internal GameComponent AddSerializedComponent(
        GameObject owner,
        AuthoringType declaration
    ) {
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(owner.scene);
        GameComponent component = owner.scene.AttachSerializedComponent(
            owner,
            new TypeRef(declaration.id),
            declaration.name,
            declaration.defaults
        );
        return RecordNewComponent(owner, component, $"Add {declaration.name}");
    }

    internal GameSystem AddSerializedSystem(
        GameScene scene,
        AuthoringType declaration
    ) {
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(scene);
        GameSystem system = scene.AttachSerializedSystem(
            new TypeRef(declaration.id),
            declaration.name,
            declaration.defaults
        );
        return RecordNewSystem(scene, system, $"Add {declaration.name}");
    }

    internal void ApplySerializedProperties(
        EngineObject target,
        AuthoringElement candidate
    ) {
        TypeRef type = GetElementType(target);
        if (candidate.typeID != type.stableID)
        {
            throw new InvalidOperationException("The prepared edit targets a different scene declaration.");
        }
        ApplySerializedProperties(target, type, candidate.properties);
    }

    private void ApplySerializedProperties(
        EngineObject target,
        TypeRef type,
        byte[] properties
    ) {
        using IDisposable execution = m_workspace.EnterSceneExecutionScope();
        GameObject? owner = (target as MissingGameComponent)?.gameObject;
        GameScene scene = owner?.scene ?? ResolveOwnerScene((MissingGameSystem)target);
        m_workspace.EnsureEditable(scene);
        int index = owner is null ? scene.GetSystemIndex((GameSystem)target) : owner.GetComponentIndex((GameComponent)target);
        byte[] before = m_sceneElementSerialization.CaptureState(target, m_workspace.serialization, m_workspace.assets);
        byte[] after;
        try
        {
            if (target is MissingGameComponent component)
            {
                component.ReplaceSerializedState(properties);
            }
            else
            {
                ((MissingGameSystem)target).ReplaceSerializedState(properties);
            }
            after = m_sceneElementSerialization.CaptureState(target, m_workspace.serialization, m_workspace.assets);
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () => RequireElementRestore(target, before));
            throw;
        }
        if (before.AsSpan().SequenceEqual(after))
        {
            return;
        }
        RecordWithRollback(
            () => RecordElement(
                "Change Script Properties",
                new SceneElementHistoryData(
                    owner is null ? SceneElementKind.System : SceneElementKind.Component,
                    scene.identity.persistentID,
                    owner?.identity.persistentID ?? Guid.Empty,
                    target.identity.persistentID,
                    type,
                    index,
                    index,
                    existsBefore: true,
                    existsAfter: true,
                    before,
                    after,
                    incomingReferences: []
                )
            ),
            () => RequireElementRestore(target, before)
        );
    }

    private GameComponent RecordNewComponent(
        GameObject owner,
        GameComponent component,
        string historyName
    ) {
        try
        {
            TypeRef typeRef = GetElementType(component);
            byte[] state = m_sceneElementSerialization.CaptureState(component, m_workspace.serialization, m_workspace.assets);
            RecordElement(
                historyName,
                new SceneElementHistoryData(
                    SceneElementKind.Component,
                    owner.scene.identity.persistentID,
                    owner.identity.persistentID,
                    component.identity.persistentID,
                    typeRef,
                    beforeIndex: -1,
                    afterIndex: owner.GetComponentIndex(component),
                    existsBefore: false,
                    existsAfter: true,
                    beforeState: [],
                    afterState: state,
                    incomingReferences: []
                )
            );
            return component;
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () =>
            {
                if (!component.isDestroyed && !owner.RemoveComponent(component))
                {
                    throw new InvalidOperationException("The unrecorded component could not be removed.");
                }
            });
            throw;
        }
    }

    private GameSystem RecordNewSystem(
        GameScene scene,
        GameSystem system,
        string historyName
    ) {
        try
        {
            RecordElement(
                historyName,
                new SceneElementHistoryData(
                    SceneElementKind.System,
                    scene.identity.persistentID,
                    Guid.Empty,
                    system.identity.persistentID,
                    GetElementType(system),
                    beforeIndex: -1,
                    afterIndex: scene.GetSystemIndex(system),
                    existsBefore: false,
                    existsAfter: true,
                    beforeState: [],
                    afterState: m_sceneElementSerialization.CaptureState(system, m_workspace.serialization, m_workspace.assets),
                    incomingReferences: []
                )
            );
            return system;
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () =>
            {
                if (!system.isDestroyed && !scene.RemoveSystem(system))
                {
                    throw new InvalidOperationException("The unrecorded system could not be removed.");
                }
            });
            throw;
        }
    }

    private TypeRef GetElementType(EngineObject element)
        => element switch
    {
        MissingGameComponent missing => missing.missingType,
        MissingGameSystem missing => missing.missingType,
        _ => GetTypeRef(element.GetType())
    };

    private void RequireElementRestore(
        EngineObject element,
        ReadOnlySpan<byte> data
    ) => m_sceneElementSerialization.RestoreState(element, data, m_workspace.serialization, m_workspace.assets);
}
