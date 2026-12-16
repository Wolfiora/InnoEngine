using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using Inno.Assets;
using Inno.Core.Collections;
using Inno.Extensibility.Types;

namespace Inno.Scene;

/// <summary>
/// Indexes systems and coordinates scene execution phases.
/// </summary>
internal sealed class SceneSystemScheduler
{
    private readonly SceneLifecycle m_sceneLifecycle = new();
    private readonly GameScene m_scene;
    private readonly SceneTypeCatalog m_types;
    private readonly SystemEntryExecutionComparer m_executionComparer = new();
    private readonly GameBehaviorLifecycleRunner m_behaviors;
    private readonly IndexedObjectStore<SystemEntry> m_systems = new();
    private readonly IndexedObjectKey<GameSystem> m_systemKey;
    private readonly IndexedObjectKey<Guid> m_persistentIDKey;
    private readonly IndexedObjectKey<int> m_typeKey;
    private readonly List<SystemEntry> m_displayOrder = [];
    private ReadOnlyCollection<GameSystem>? m_displayView;
    private SystemEntry[]? m_executionSnapshot;

    internal SceneSystemScheduler(
        GameScene scene,
        SceneTypeCatalog types
    ) {
        m_scene = scene;
        m_types = types;
        m_behaviors = new GameBehaviorLifecycleRunner(scene);
        m_systemKey = m_systems.DefineKey<GameSystem>("scene.system", IndexedObjectKeyFlags.Unique);
        m_persistentIDKey = m_systems.DefineKey<Guid>("scene.system.persistent-id", IndexedObjectKeyFlags.Unique);
        m_typeKey = m_systems.DefineKey<int>("scene.system.type");
    }

    internal ulong revision { get; private set; }

    internal TSystem Add<TSystem>()
        where TSystem : GameSystem, new()
            => (TSystem)Add(typeof(TSystem), persistentID: null, invokeReset: true);

    internal GameSystem Add(
        Type systemType,
        Guid? persistentID,
        bool invokeReset
    ) {
        ArgumentNullException.ThrowIfNull(systemType);
        if (!m_types.TryGetSystem(systemType, out SceneSystemTypeDescriptor? descriptor)
            || !descriptor!.isConcrete
        ) {
            throw new ArgumentException(
                $"Type '{systemType.FullName}' is not an active concrete GameSystem.",
                nameof(systemType)
            );
        }

        GameSystem system = (GameSystem)m_types.snapshot.CreateInstance(systemType);
        Add(system, descriptor, persistentID, invokeReset);
        return system;
    }

    internal void Add(
        GameSystem system,
        Guid? persistentID = null,
        bool invokeReset = true
    ) {
        ArgumentNullException.ThrowIfNull(system);
        SceneSystemTypeDescriptor descriptor = m_types.GetSystem(system.GetType());
        Add(system, descriptor, persistentID, invokeReset);
    }

    internal MissingGameSystem AddMissing(
        TypeRef missingType,
        string missingTypeName,
        ReadOnlySpan<byte> serializedState,
        Guid? persistentID,
        IReadOnlyList<AssetDependency>? dependencies = null
    ) {
        var system = new MissingGameSystem(missingType, missingTypeName, serializedState, dependencies);
        Add(system, m_types.GetSystem(typeof(MissingGameSystem)), persistentID, invokeReset: false);
        return system;
    }

    internal bool Contains(GameSystem system) => TryGetEntry(system, out _);

    internal bool Remove(GameSystem system)
    {
        if (!TryGetEntry(system, out SystemEntry? entry))
        {
            return false;
        }
        m_scene.EnsureIdentityDomain();
        m_systems.Remove(entry!);
        m_displayOrder.Remove(entry!);
        RefreshDisplayIndices();
        InvalidateSnapshots();
        DestroyAndDetach(system);
        return true;
    }

    internal void Reset(GameSystem system)
    {
        if (!TryGetEntry(system, out _))
        {
            throw new InvalidOperationException($"GameSystem '{system.GetType().FullName}' is not registered.");
        }
        system.DispatchReset();
    }

    internal IReadOnlyList<GameSystem> GetSystems()
    {
        if (m_displayView is not null)
        {
            return m_displayView;
        }

        var snapshot = new GameSystem[m_displayOrder.Count];
        for (int i = 0; i < snapshot.Length; i++)
        {
            snapshot[i] = m_displayOrder[i].system;
        }
        return m_displayView = Array.AsReadOnly(snapshot);
    }

    internal int GetIndex(GameSystem system)
    {
        if (!TryGetEntry(system, out SystemEntry? entry))
        {
            throw new InvalidOperationException("The GameSystem is not registered with this scene.");
        }
        return entry!.displayIndex;
    }

    internal void SetIndex(
        GameSystem system,
        int systemIndex
    ) {
        if (!TryGetEntry(system, out SystemEntry? entry))
        {
            throw new InvalidOperationException("The GameSystem is not registered with this scene.");
        }
        int currentIndex = entry!.displayIndex;
        int targetIndex = Math.Clamp(systemIndex, 0, m_displayOrder.Count - 1);
        if (currentIndex == targetIndex)
        {
            return;
        }
        m_displayOrder.RemoveAt(currentIndex);
        m_displayOrder.Insert(targetIndex, entry);
        RefreshDisplayIndices();
        InvalidateSnapshots();
    }

    internal void ReplaceForReload(
        GameSystem previous,
        GameSystem replacement,
        int replacementRuntimeTypeID
    ) {
        if (!TryGetEntry(previous, out SystemEntry? entry))
        {
            throw new InvalidOperationException("The GameSystem being replaced is not registered.");
        }
        if (TryGetEntry(replacement, out _))
        {
            throw new InvalidOperationException("The replacement GameSystem is already registered.");
        }
        previous.ValidateIdentityForReplacement();
        if (replacement.identity.runtimeID is not null)
        {
            throw new InvalidOperationException("The replacement GameSystem already has a registered identity.");
        }

        bool attachedHere = replacement.ownerScene is null;
        if (attachedHere)
        {
            replacement.Attach(m_scene);
        }
        else if (!ReferenceEquals(replacement.ownerScene, m_scene))
        {
            throw new InvalidOperationException("The replacement GameSystem belongs to another scene.");
        }
        Guid persistentID = previous.identity.persistentID;
        try
        {
            _ = previous.ReleaseIdentityForReplacement();
            replacement.RegisterIdentity(persistentID);
            m_systems.Add(entry!)
                .Set(m_systemKey, replacement)
                .Set(m_typeKey, replacementRuntimeTypeID);
            entry!.system = replacement;
            entry.runtimeTypeID = replacementRuntimeTypeID;
            InvalidateSnapshots();
        }
        catch (Exception exception)
        {
            List<Exception>? rollbackFailures = null;
            if (replacement.identity.runtimeID is not null)
            {
                try
                {
                    _ = replacement.ReleaseIdentityForReplacement();
                }
                catch (Exception rollbackFailure)
                {
                    rollbackFailures ??= [];
                    rollbackFailures.Add(rollbackFailure);
                }
            }
            if (previous.identity.runtimeID is null)
            {
                try
                {
                    previous.RegisterIdentity(persistentID);
                }
                catch (Exception rollbackFailure)
                {
                    rollbackFailures ??= [];
                    rollbackFailures.Add(rollbackFailure);
                }
            }
            if (attachedHere && !replacement.isDestroyed)
            {
                try
                {
                    replacement.Detach();
                }
                catch (Exception rollbackFailure)
                {
                    rollbackFailures ??= [];
                    rollbackFailures.Add(rollbackFailure);
                }
            }
            if (rollbackFailures is null)
            {
                throw;
            }
            throw new InvalidOperationException(
                "GameSystem hot-reload replacement failed and its identity rollback was incomplete.",
                new AggregateException([exception, .. rollbackFailures])
            );
        }
    }

    internal void NotifyGameBehaviorActivationChanged(GameBehavior behavior) => m_behaviors.Refresh(behavior);

    internal void NotifyGameSystemActivationChanged(GameSystem system)
    {
        if (m_scene.canDispatch && TryGetEntry(system, out _))
        {
            _ = m_sceneLifecycle.Prepare(system, m_scene);
        }
    }

    internal void NotifyHierarchyActivationChanged() => m_behaviors.RefreshAll();

    internal void DestroyGameBehavior(GameBehavior behavior) => m_behaviors.Destroy(behavior);

    internal void NotifyGameBehaviorStructureChanged() => m_behaviors.Invalidate();

    internal void FixedUpdate()
    {
        using IDisposable iteration = m_scene.BeginExecutionPhase();
        m_behaviors.FixedUpdate();
        SystemEntry[] systems = GetExecutionSnapshot();
        for (int i = 0; i < systems.Length; i++)
        {
            GameSystem system = systems[i].system;
            if (!m_scene.canDispatch)
            {
                break;
            }
            if (m_sceneLifecycle.Prepare(system, m_scene) && ((ISceneLifecycleObject)system).lifecycleIsActive)
            {
                system.DispatchFixedUpdate();
            }
        }
    }

    internal void Update()
    {
        using IDisposable iteration = m_scene.BeginExecutionPhase();
        m_behaviors.Update();
        SystemEntry[] systems = GetExecutionSnapshot();
        for (int i = 0; i < systems.Length; i++)
        {
            GameSystem system = systems[i].system;
            if (!m_scene.canDispatch)
            {
                break;
            }
            if (!m_sceneLifecycle.Prepare(system, m_scene) || !((ISceneLifecycleObject)system).lifecycleIsActive)
            {
                continue;
            }
            if (!system.lifecycleStartCalled)
            {
                system.lifecycleStartCalled = true;
                ((ISceneLifecycleObject)system).DispatchStart();
                if (!m_scene.canDispatch || system.isDestroyed)
                {
                    break;
                }
            }
            system.DispatchUpdate();
        }
    }

    internal void LateUpdate()
    {
        using IDisposable iteration = m_scene.BeginExecutionPhase();
        m_behaviors.LateUpdate();
        SystemEntry[] systems = GetExecutionSnapshot();
        for (int i = 0; i < systems.Length; i++)
        {
            GameSystem system = systems[i].system;
            if (!m_scene.canDispatch)
            {
                break;
            }
            if (m_sceneLifecycle.Prepare(system, m_scene)
                && ((ISceneLifecycleObject)system).lifecycleIsActive
                && system.lifecycleStartCalled
            ) {
                system.DispatchLateUpdate();
            }
        }
    }

    internal void Clear()
    {
        IReadOnlyList<GameSystem> systems = GetSystems();
        m_displayOrder.Clear();
        m_systems.RemoveAll();
        InvalidateSnapshots();
        Exception? firstException = null;
        for (int i = 0; i < systems.Count; i++)
        {
            try
            {
                DestroyAndDetach(systems[i]);
            }
            catch (Exception exception)
            {
                firstException ??= exception;
            }
        }
        if (firstException is not null)
        {
            throw new InvalidOperationException("One or more systems failed while unloading.", firstException);
        }
    }

    private void Add(
        GameSystem system,
        SceneSystemTypeDescriptor descriptor,
        Guid? persistentID,
        bool invokeReset
    ) {
        m_scene.EnsureCanRegisterMember();
        if (TryGetEntry(system, out _))
        {
            throw new InvalidOperationException(
                $"System '{descriptor.displayName}' is already registered with scene '{m_scene.name}'."
            );
        }
        if (!descriptor.allowsMultiple && m_systems.First(m_typeKey, descriptor.runtimeTypeID) is not null)
        {
            throw new InvalidOperationException(
                $"Scene '{m_scene.name}' already contains GameSystem '{descriptor.displayName}'."
            );
        }

        system.Attach(m_scene);
        SystemEntry? entry = null;
        try
        {
            system.RegisterIdentity(persistentID);
            entry = new SystemEntry(system, descriptor.runtimeTypeID, m_displayOrder.Count);
            m_systems.Add(entry)
                .Set(m_systemKey, system)
                .Set(m_persistentIDKey, system.identity.persistentID)
                .Set(m_typeKey, descriptor.runtimeTypeID);
            m_displayOrder.Add(entry);
            InvalidateSnapshots();
            if (invokeReset)
            {
                system.DispatchReset();
            }
        }
        catch
        {
            if (entry is not null)
            {
                m_displayOrder.Remove(entry);
                m_systems.Remove(entry);
                RefreshDisplayIndices();
                InvalidateSnapshots();
            }
            if (!system.isDestroyed)
            {
                system.Detach();
            }
            throw;
        }
    }

    private bool TryGetEntry(
        GameSystem system,
        out SystemEntry? entry
    ) {
        entry = m_systems.First(m_systemKey, system);
        return entry is not null;
    }

    private SystemEntry[] GetExecutionSnapshot()
    {
        if (m_executionSnapshot is null)
        {
            m_executionSnapshot = [.. m_displayOrder];
        }

        bool needsSort = false;
        for (int i = 0; i < m_executionSnapshot.Length; i++)
        {
            SystemEntry entry = m_executionSnapshot[i];
            int executionOrder = entry.system.order;
            if (entry.executionOrder == executionOrder)
            {
                continue;
            }
            entry.executionOrder = executionOrder;
            needsSort = true;
        }
        if (needsSort || !IsExecutionOrderValid(m_executionSnapshot))
        {
            Array.Sort(m_executionSnapshot, m_executionComparer);
        }
        return m_executionSnapshot;
    }

    private void RefreshDisplayIndices()
    {
        for (int i = 0; i < m_displayOrder.Count; i++)
        {
            m_displayOrder[i].displayIndex = i;
        }
    }

    private void InvalidateSnapshots()
    {
        revision++;
        m_displayView = null;
        m_executionSnapshot = null;
    }

    private void DestroyAndDetach(GameSystem system)
    {
        try
        {
            m_sceneLifecycle.Destroy(system);
        }
        finally
        {
            if (!system.isDestroyed)
            {
                system.Detach();
            }
        }
    }

    private bool IsExecutionOrderValid(SystemEntry[] entries)
    {
        for (int i = 1; i < entries.Length; i++)
        {
            if (m_executionComparer.Compare(entries[i - 1], entries[i]) > 0)
            {
                return false;
            }
        }
        return true;
    }

    private sealed class SystemEntry(
        GameSystem system,
        int runtimeTypeID,
        int displayIndex
    ) {
        internal GameSystem system { get; set; } = system;
        internal int runtimeTypeID { get; set; } = runtimeTypeID;
        internal int displayIndex { get; set; } = displayIndex;
        internal int executionOrder { get; set; } = system.order;
    }

    private sealed class SystemEntryExecutionComparer : IComparer<SystemEntry>
    {
        /// <summary>
        /// Compares two values according to the deterministic ordering used by this collection.
        /// </summary>
        /// <param name="left">
        /// The left consumed by compare; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <param name="right">
        /// The right consumed by compare; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <returns>
        /// The scalar result calculated from the supplied inputs.
        /// </returns>
        public int Compare(
            SystemEntry? left,
            SystemEntry? right
        ) {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }
            if (left is null)
            {
                return -1;
            }
            if (right is null)
            {
                return 1;
            }
            int orderComparison = left.executionOrder.CompareTo(right.executionOrder);
            return orderComparison != 0
                   ? orderComparison
                   : left.displayIndex.CompareTo(right.displayIndex);
        }
    }
}
