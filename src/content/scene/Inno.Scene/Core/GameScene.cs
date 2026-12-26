using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene.Components;
using Inno.Scene.Layers;
using Inno.Scripting.Api;

namespace Inno.Scene;

/// <summary>
/// Owns a runtime scene, including its objects, components, hierarchy, and systems.
/// </summary>
/// <remarks>
/// Create and remove members within the owning session's execution scope. Scene-wide object and component
/// queries expose committed additions after the current scene lifecycle stage. References to removed members
/// become unavailable immediately. The returned members expose live values on the owner thread.
/// </remarks>
[RequiresSerializationConverter]
public sealed class GameScene : EngineObject, ISerializable
{
    private readonly ComponentFactory m_componentFactory = new();
    private readonly SceneTypeCatalog m_types;
    private readonly SceneStore m_store;
    private readonly HierarchyService m_hierarchy;
    private readonly ActivationService m_activation = new();
    private readonly SceneSystemScheduler m_systems;
    private ulong m_metadataRevision;
    private string m_name;
    private SceneWorld? m_ownerWorld;
    private bool m_isLoaded;
    private bool m_isUnloading;
    private AssetObject? m_sourceAsset;

    /// <summary>
    /// Creates an empty scene.
    /// </summary>
    /// <param name="name">
    /// Initial scene name.
    /// </param>
    public GameScene(string name = "Untitled Scene")
        : this(SceneWorld.current.typeCatalog, name, persistentID: null) {}

    internal GameScene(
        SceneTypeCatalog types,
        string name,
        Guid? persistentID
    ) {
        ArgumentNullException.ThrowIfNull(types);
        m_types = types;
        m_name = name ?? string.Empty;
        m_store = new SceneStore(types);
        m_hierarchy = new HierarchyService(this);
        m_systems = new SceneSystemScheduler(this, types);
        RegisterIdentity(persistentID);
    }

    /// <summary>
    /// Gets or sets the scene display name.
    /// </summary>
    public string name
    {
        get => m_name;
        set
        {
            EnsureNotDestroyed();
            string next = value ?? string.Empty;
            if (next != m_name)
            {
                m_name = next;
                m_metadataRevision++;
            }
        }
    }

    /// <summary>
    /// Gets whether this scene is currently owned by <see cref="World"/>.
    /// </summary>
    public bool isLoaded => m_isLoaded;

    /// <summary>
    /// Gets the owner-local change counter for object membership, parentage and sibling ordering.
    /// </summary>
    /// <remarks>
    /// Use this counter only to invalidate derived views of this live scene. It is not a persistent
    /// identity, data format or guarantee that object properties remain unchanged.
    /// </remarks>
    public ulong hierarchyRevision => m_hierarchy.revision;

    /// <summary>
    /// Gets the scene-local revision of object and component registrations and system membership.
    /// </summary>
    [ScriptingApiIgnore]
    public ulong elementRevision => unchecked((ulong)structureRevision + m_systems.revision);

    /// <summary>
    /// Gets the scene-local revision of the hierarchy, object metadata, components and systems.
    /// Compare only within this scene instance. Ordinary component property writes use separate inspection.
    /// </summary>
    [ScriptingApiIgnore]
    public ulong presentationRevision
        => unchecked(hierarchyRevision + elementRevision + m_metadataRevision);

    /// <summary>
    /// Creates a game object with a mandatory transform component.
    /// </summary>
    /// <param name="name">
    /// Initial game object name.
    /// </param>
    /// <param name="parent">
    /// An optional parent in this scene. The new object keeps its initial local transform.
    /// </param>
    /// <returns>
    /// The created game object.
    /// </returns>
    public GameObject CreateObject(
        string name = "GameObject",
        Transform? parent = null
    ) => CreateObject(name, persistentID: null, transformPersistentID: null, invokeReset: true, parent);

    /// <summary>
    /// Creates an object with validated metadata and a local position before it enters the committed object store.
    /// </summary>
    /// <param name="name">
    /// The initial object name.
    /// </param>
    /// <param name="localPosition">
    /// The finite position relative to the destination parent.
    /// </param>
    /// <param name="parent">
    /// An optional parent in this scene.
    /// </param>
    /// <param name="tag">
    /// The nonblank initial tag.
    /// </param>
    /// <param name="layer">
    /// The initial object layer.
    /// </param>
    /// <returns>
    /// The initialized object.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The name or tag is blank or a position coordinate is not finite.
    /// </exception>
    [ScriptingApiIgnore]
    public GameObject CreateObject(
        string name,
        Vector3 localPosition,
        Transform? parent = null,
        string tag = GameObject.DEFAULT_TAG,
        GameLayer layer = default
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        if (!float.IsFinite(localPosition.x) || !float.IsFinite(localPosition.y) || !float.IsFinite(localPosition.z))
        {
            throw new ArgumentException("An initial position must be finite.", nameof(localPosition));
        }
        return CreateObject(name, persistentID: null, transformPersistentID: null, invokeReset: true, parent, localPosition, tag, layer);
    }

    /// <summary>
    /// Creates a connected instance of an imported prefab in this loaded scene.
    /// </summary>
    /// <param name="prefab">
    /// The prefab asset that supplies the object subtree.
    /// </param>
    /// <param name="parent">
    /// Optional parent for the new instance.
    /// </param>
    /// <returns>
    /// The newly instantiated prefab root.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The prefab is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The scene is not loaded in its owning world or prefab services are unavailable.
    /// </exception>
    public GameObject InstantiatePrefab(
        PrefabAsset prefab,
        Transform? parent = null
    ) => (m_ownerWorld ?? throw new InvalidOperationException("The scene is not loaded in a world."))
        .InstantiatePrefab(prefab, this, parent);

    /// <summary>
    /// Recursively destroys a game object and its complete child subtree.
    /// </summary>
    /// <param name="gameObject">
    /// Root object to destroy.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the object belonged to this scene and was destroyed.
    /// </returns>
    public bool DestroyObject(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        if (!Contains(gameObject))
        {
            return false;
        }
        EnsureIdentityDomain();
        Guid persistentID = gameObject.identity.persistentID;
        Exception? firstException = null;

        Transform[] children = gameObject.transform.children.ToArray();
        for (int i = 0; i < children.Length; i++)
        {
            try
            {
                DestroyObject(children[i].gameObject);
            }
            catch (Exception exception)
            {
                firstException ??= exception;
            }
        }

        m_hierarchy.Unregister(gameObject.transform);
        IReadOnlyList<SceneStoreRemovedComponent> removed = m_store.RemoveObject(gameObject);
        for (int i = 0; i < removed.Count; i++)
        {
            GameBehavior component = removed[i].component;
            try
            {
                if (removed[i].wasCommitted)
                {
                    m_systems.DestroyGameBehavior(component);
                }
            }
            catch (Exception exception)
            {
                firstException ??= exception;
            }
            try
            {
                if (!component.isDestroyed)
                {
                    component.Detach();
                }
            }
            catch (Exception exception)
            {
                firstException ??= exception;
            }
        }
        m_systems.NotifyGameBehaviorStructureChanged();

        gameObject.DestroyDirect();
        if (firstException is not null)
        {
            throw new InvalidOperationException($"A destruction callback failed for GameObject '{persistentID}'.", firstException);
        }
        return true;
    }

    /// <summary>
    /// Gets all committed live game objects in scene storage order.
    /// </summary>
    /// <returns>
    /// A stable object snapshot.
    /// </returns>
    public IReadOnlyList<GameObject> GetObjects()
    {
        EnsureNotDestroyed();
        return m_store.GetObjects();
    }

    /// <summary>
    /// Gets all committed live behaviors assignable to the requested type, including inactive and disabled instances.
    /// </summary>
    /// <typeparam name="TComponent">
    /// The registered behavior type to query.
    /// </typeparam>
    /// <returns>
    /// A read-only snapshot grouped by concrete type. Query again after structural changes.
    /// </returns>
    /// <remarks>
    /// Read on the scene owner thread. The snapshot does not extend the lifetime of its behaviors.
    /// </remarks>
    public IReadOnlyList<TComponent> GetComponents<TComponent>()
        where TComponent : GameBehavior
    {
        EnsureNotDestroyed();
        return m_store.GetComponents<TComponent>(m_types.GetComponent(typeof(TComponent)));
    }

    /// <summary>
    /// Finds the first game object with an ordinally matching name.
    /// </summary>
    /// <param name="name">
    /// Name to find.
    /// </param>
    /// <returns>
    /// The first match, or <see langword="null"/> when no object matches.
    /// </returns>
    public GameObject? FindObject(string name)
    {
        EnsureNotDestroyed();
        ArgumentNullException.ThrowIfNull(name);
        return m_store.FindObject(name);
    }

    /// <summary>
    /// Finds the first game object with an ordinally matching tag in scene storage order.
    /// </summary>
    /// <param name="tag">
    /// Tag to find.
    /// </param>
    /// <returns>
    /// The first match, or <see langword="null"/> when no object matches.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="tag"/> is empty or contains only white-space characters.
    /// </exception>
    public GameObject? FindObjectWithTag(string tag)
    {
        EnsureNotDestroyed();
        return m_store.FindObjectWithTag(GameObject.NormalizeTag(tag));
    }

    /// <summary>
    /// Finds every game object with an ordinally matching tag in scene storage order.
    /// </summary>
    /// <param name="tag">
    /// Tag to find.
    /// </param>
    /// <returns>
    /// A stable snapshot containing every matching game object.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="tag"/> is empty or contains only white-space characters.
    /// </exception>
    public IReadOnlyList<GameObject> FindObjectsWithTag(string tag)
    {
        EnsureNotDestroyed();
        return m_store.FindObjectsWithTag(GameObject.NormalizeTag(tag));
    }

    /// <summary>
    /// Finds the first game object assigned to a layer in scene storage order.
    /// </summary>
    /// <param name="layer">
    /// The layer slot to find.
    /// </param>
    /// <returns>
    /// The first matching game object, or <see langword="null"/> when no object matches.
    /// </returns>
    public GameObject? FindObjectWithLayer(GameLayer layer)
    {
        EnsureNotDestroyed();
        return m_store.FindObjectWithLayer(layer);
    }

    /// <summary>
    /// Finds every game object assigned to one layer in scene storage order.
    /// </summary>
    /// <param name="layer">
    /// The layer slot to find.
    /// </param>
    /// <returns>
    /// A stable snapshot containing every matching game object.
    /// </returns>
    public IReadOnlyList<GameObject> FindObjectsWithLayer(GameLayer layer)
    {
        EnsureNotDestroyed();
        return m_store.FindObjectsWithLayer(layer);
    }

    /// <summary>
    /// Finds every game object assigned to any layer contained in a mask.
    /// </summary>
    /// <param name="layers">
    /// The set of accepted layer slots.
    /// </param>
    /// <returns>
    /// A stable snapshot in scene storage order.
    /// </returns>
    public IReadOnlyList<GameObject> FindObjectsWithLayers(GameLayerMask layers)
    {
        EnsureNotDestroyed();
        return m_store.FindObjectsWithLayers(layers);
    }

    /// <summary>
    /// Creates and registers a parameterless game system.
    /// </summary>
    /// <typeparam name="TSystem">
    /// Concrete system type.
    /// </typeparam>
    /// <returns>
    /// The registered system.
    /// </returns>
    public TSystem AddSystem<TSystem>()
        where TSystem : GameSystem, new()
    {
        EnsureNotDestroyed();
        return m_systems.Add<TSystem>();
    }

    /// <summary>
    /// Creates and registers a concrete game system by runtime type.
    /// </summary>
    /// <param name="systemType">
    /// The system type consumed by add system; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated game system that represents the completed operation.
    /// </returns>
    public GameSystem AddSystem(Type systemType)
    {
        EnsureNotDestroyed();
        if (systemType == typeof(MissingGameSystem))
        {
            throw new ArgumentException(
                $"{nameof(MissingGameSystem)} instances are created only by scene restoration.",
                nameof(systemType)
            );
        }
        return m_systems.Add(systemType, persistentID: null, invokeReset: true);
    }

    /// <summary>
    /// Registers a game system instance.
    /// </summary>
    /// <param name="system">
    /// System to register.
    /// </param>
    public void AddSystem(GameSystem system)
    {
        EnsureNotDestroyed();
        m_systems.Add(system);
    }

    /// <summary>
    /// Removes a registered game system.
    /// </summary>
    /// <param name="system">
    /// System to remove.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the system was registered.
    /// </returns>
    public bool RemoveSystem(GameSystem system)
    {
        EnsureNotDestroyed();
        ArgumentNullException.ThrowIfNull(system);
        return m_systems.Remove(system);
    }

    /// <summary>
    /// Explicitly restores a registered system to its default state.
    /// </summary>
    /// <param name="system">
    /// The system consumed by reset system; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void ResetSystem(GameSystem system)
    {
        EnsureNotDestroyed();
        ArgumentNullException.ThrowIfNull(system);
        m_systems.Reset(system);
    }

    /// <summary>
    /// Gets registered systems in display and serialization order.
    /// Explicit <see cref="GameSystem.order"/> values independently control lifecycle execution priority.
    /// </summary>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public IReadOnlyList<GameSystem> GetSystems()
    {
        EnsureNotDestroyed();
        return m_systems.GetSystems();
    }

    /// <summary>
    /// Gets the display index of a registered system.
    /// </summary>
    /// <param name="system">
    /// Registered system to locate.
    /// </param>
    /// <returns>
    /// The zero-based display index.
    /// </returns>
    public int GetSystemIndex(GameSystem system)
    {
        EnsureNotDestroyed();
        ArgumentNullException.ThrowIfNull(system);
        return m_systems.GetIndex(system);
    }

    /// <summary>
    /// Moves a registered system to a requested display and serialization index.
    /// This operation does not change its explicit <see cref="GameSystem.order"/>.
    /// </summary>
    /// <param name="system">
    /// Registered system to move.
    /// </param>
    /// <param name="systemIndex">
    /// Requested zero-based display index.
    /// </param>
    public void SetSystemIndex(
        GameSystem system,
        int systemIndex
    ) {
        EnsureNotDestroyed();
        ArgumentNullException.ThrowIfNull(system);
        m_systems.SetIndex(system, systemIndex);
    }

    /// <summary>
    /// Attaches detached worker-owned component data with a new scene identity.
    /// </summary>
    /// <param name="owner">
    /// The object in this scene receiving the component.
    /// </param>
    /// <param name="type">
    /// Stable component identity from the published declaration.
    /// </param>
    /// <param name="name">
    /// Qualified type name retained if the declaration disappears.
    /// </param>
    /// <param name="properties">
    /// Serialized default properties from the authoring worker.
    /// </param>
    /// <returns>
    /// The document representation, which preserves properties without running project code.
    /// </returns>
    [ScriptingApiIgnore]
    public MissingGameBehavior AttachSerializedComponent(
        GameObject owner,
        TypeRef type,
        string name,
        ReadOnlySpan<byte> properties
    ) {
        EnsureNotDestroyed();
        return AddMissingComponent(owner, type, name, properties, persistentID: null);
    }

    /// <summary>
    /// Attaches detached worker-owned system data with a new scene identity.
    /// </summary>
    /// <param name="type">
    /// Stable system identity from the published declaration.
    /// </param>
    /// <param name="name">
    /// Qualified type name retained if the declaration disappears.
    /// </param>
    /// <param name="properties">
    /// Serialized default properties from the authoring worker.
    /// </param>
    /// <returns>
    /// The document representation without executable project code.
    /// </returns>
    [ScriptingApiIgnore]
    public MissingGameSystem AttachSerializedSystem(
        TypeRef type,
        string name,
        ReadOnlySpan<byte> properties
    ) {
        EnsureNotDestroyed();
        return AddMissingSystem(type, name, properties, persistentID: null);
    }

    internal SceneTypeCatalog typeCatalog => m_types;
    internal long structureRevision => m_store.structureRevision;
    internal int rootCount => m_hierarchy.rootCount;

    internal bool isActive => m_isLoaded && !m_isUnloading && !isDestroyed;
    internal bool canDispatch => isActive && m_ownerWorld is { canDispatchLifecycle: true };

    internal GameSystem AddSystem(
        Type systemType,
        Guid? persistentID,
        bool invokeReset
    ) => m_systems.Add(systemType, persistentID, invokeReset);

    internal MissingGameSystem AddMissingSystem(
        TypeRef missingType,
        string missingTypeName,
        ReadOnlySpan<byte> serializedState,
        Guid? persistentID,
        IReadOnlyList<AssetDependency>? dependencies = null
    ) => m_systems.AddMissing(missingType, missingTypeName, serializedState, persistentID, dependencies);

    internal bool Contains(GameObject gameObject) => !isDestroyed && m_store.Contains(gameObject);

    internal bool Contains(GameSystem system) => m_systems.Contains(system);

    internal void NotifyObjectMetadataChanged(GameObject gameObject)
    {
        EnsureOwned(gameObject);
        m_store.NotifyObjectMetadataChanged(gameObject);
        m_metadataRevision++;
    }

    internal GameBehavior AddComponent(
        GameObject owner,
        Type componentType,
        Guid? persistentID,
        bool invokeReset
    ) {
        EnsureOwned(owner);
        EnsureCanRegisterMember();
        ArgumentNullException.ThrowIfNull(componentType);
        if (componentType == typeof(MissingGameBehavior))
        {
            throw new ArgumentException(
                $"{nameof(MissingGameBehavior)} instances are created only by scene restoration.",
                nameof(componentType)
            );
        }
        if (!typeof(GameBehavior).IsAssignableFrom(componentType))
        {
            throw new ArgumentException($"Type '{componentType.FullName}' is not a scene component.", nameof(componentType));
        }

        if (!m_types.TryGetComponent(componentType, out SceneComponentTypeDescriptor? descriptor)
            || !descriptor!.isConcrete
        ) {
            throw new ArgumentException(
                $"Type '{componentType.FullName}' is not an active concrete scene component.",
                nameof(componentType)
            );
        }

        bool allowsMultiple = descriptor.allowsMultiple;
        GameBehavior component = m_componentFactory.Create(componentType, m_types.snapshot);
        component.lifecyclePhases = descriptor.behaviorPhases;
        component.Attach(owner);
        bool addedToStore = false;
        bool registeredHierarchy = false;
        try
        {
            component.RegisterIdentity(persistentID);
            m_store.AddComponent(owner, component, descriptor, allowsMultiple);
            addedToStore = true;
            if (component is Transform transform)
            {
                owner.BindTransform(transform);
                m_hierarchy.Register(transform);
                registeredHierarchy = true;
                m_activation.RecomputeSubtree(owner);
            }

            if (invokeReset)
            {
                component.DispatchReset();
            }
            m_systems.NotifyGameBehaviorActivationChanged(component);
            return component;
        }
        catch
        {
            if (registeredHierarchy && component is Transform transform)
            {
                m_hierarchy.Unregister(transform);
            }
            if (addedToStore)
            {
                m_store.RemoveComponent(owner, component);
            }
            if (!component.isDestroyed)
            {
                component.Detach();
            }
            throw;
        }
    }

    internal bool RemoveComponent(
        GameObject owner,
        GameBehavior component
    ) {
        EnsureOwned(owner);
        EnsureIdentityDomain();
        if (!ReferenceEquals(component.ownerOrNull, owner))
        {
            return false;
        }
        if (component is Transform)
        {
            throw new InvalidOperationException("The mandatory Transform component cannot be removed.");
        }
        SceneStoreRemovalKind removal = m_store.RemoveComponent(owner, component);
        if (removal == SceneStoreRemovalKind.None)
        {
            return false;
        }

        try
        {
            if (removal == SceneStoreRemovalKind.RemovedCommitted)
            {
                m_systems.DestroyGameBehavior(component);
            }
        }
        finally
        {
            if (!component.isDestroyed)
            {
                component.Detach();
            }
            m_systems.NotifyGameBehaviorStructureChanged();
        }
        return true;
    }

    internal MissingGameBehavior AddMissingComponent(
        GameObject owner,
        TypeRef missingType,
        string missingTypeName,
        ReadOnlySpan<byte> serializedState,
        Guid? persistentID,
        IReadOnlyList<AssetDependency>? dependencies = null
    ) {
        EnsureOwned(owner);
        EnsureCanRegisterMember();
        var component = new MissingGameBehavior(missingType, missingTypeName, serializedState, dependencies);
        component.Attach(owner);
        bool addedToStore = false;
        try
        {
            component.RegisterIdentity(persistentID);
            SceneComponentTypeDescriptor descriptor = m_types.GetComponent(typeof(MissingGameBehavior));
            m_store.AddComponent(owner, component, descriptor, allowsMultiple: true);
            addedToStore = true;
            return component;
        }
        catch
        {
            if (addedToStore)
            {
                m_store.RemoveComponent(owner, component);
            }
            if (!component.isDestroyed)
            {
                component.Detach();
            }
            throw;
        }
    }

    internal void ResetComponent(
        GameObject owner,
        GameBehavior component
    ) {
        EnsureOwned(owner);
        ArgumentNullException.ThrowIfNull(component);
        if (!ReferenceEquals(component.ownerOrNull, owner))
        {
            throw new InvalidOperationException(
                $"GameBehavior '{component.GetType().FullName}' is not attached to GameObject '{owner.name}'."
            );
        }
        component.DispatchReset();
    }

    internal IReadOnlyList<GameBehavior> GetComponents(GameObject owner)
    {
        EnsureOwned(owner);
        return m_store.GetComponents(owner);
    }

    internal IReadOnlyList<TComponent> GetComponents<TComponent>(GameObject owner)
        where TComponent : GameBehavior
    {
        EnsureOwned(owner);
        return m_store.GetComponents<TComponent>(owner, m_types.GetComponent(typeof(TComponent)));
    }

    internal int GetComponentIndex(
        GameObject owner,
        GameBehavior component
    ) {
        EnsureOwned(owner);
        return m_store.GetComponentIndex(owner, component);
    }

    internal void SetComponentIndex(
        GameObject owner,
        GameBehavior component,
        int componentIndex
    ) {
        EnsureOwned(owner);
        m_store.SetComponentIndex(owner, component, componentIndex);
    }

    internal bool TryGetComponent<TComponent>(
        GameObject owner,
        out TComponent? component
    ) where TComponent : GameBehavior
    {
        EnsureOwned(owner);
        return m_store.TryGetComponent(owner, m_types.GetComponent(typeof(TComponent)), out component);
    }

    internal bool TryGetComponent(
        GameObject owner,
        Type componentType,
        out GameBehavior? component
    ) {
        EnsureOwned(owner);
        ArgumentNullException.ThrowIfNull(componentType);
        if (!m_types.TryGetComponent(componentType, out SceneComponentTypeDescriptor? descriptor))
        {
            component = null;
            return false;
        }
        return m_store.TryGetComponent(owner, descriptor!, out component);
    }

    internal IReadOnlyList<GameObject> Query<T1>()
        where T1 : GameBehavior => m_store.Query(m_types.GetComponent(typeof(T1)));

    internal IReadOnlyList<GameObject> Query<T1, T2>()
        where T1 : GameBehavior
        where T2 : GameBehavior
            => m_store.Query(m_types.GetComponent(typeof(T1)), m_types.GetComponent(typeof(T2)));

    internal IReadOnlyList<GameObject> Query<T1, T2, T3>()
        where T1 : GameBehavior
        where T2 : GameBehavior
        where T3 : GameBehavior
            => m_store.Query(
                m_types.GetComponent(typeof(T1)),
                m_types.GetComponent(typeof(T2)),
                m_types.GetComponent(typeof(T3))
            );

    internal IDisposable BeginExecutionPhase() => m_store.BeginExecutionPhase();

    internal bool CanLoadFrom(SceneTypeCatalog types) => !isDestroyed && !m_isUnloading && ReferenceEquals(m_types, types);

    internal bool ContainsCommitted(GameObject gameObject) => m_store.ContainsCommitted(gameObject);

    internal bool ContainsCommitted(GameBehavior component) => m_store.ContainsCommitted(component);

    internal SceneStructureSnapshot CaptureStructure() => m_store.CaptureStructure();

    internal IReadOnlyList<GameObject> GetOwnedObjects() => m_store.GetOwnedObjects();

    internal GameObject? FindObject(Guid persistentID) => m_store.FindObject(persistentID);

    internal GameBehavior? FindComponent(Guid persistentID) => m_store.FindComponent(persistentID);

    internal void ReplaceComponentForReload(
        GameBehavior previous,
        GameBehavior replacement,
        int replacementRuntimeTypeID
    ) {
        GameObject owner = previous.ownerOrNull
                           ?? throw new InvalidOperationException("The component being replaced is detached.");
        if (!Contains(owner) || previous is Transform || replacement is Transform)
        {
            throw new InvalidOperationException("Only attached non-Transform components can be hot reloaded.");
        }
        previous.ValidateIdentityForReplacement();
        if (replacement.identity.runtimeID is not null)
        {
            throw new InvalidOperationException("The replacement component already has a registered identity.");
        }
        bool attachedHere = replacement.ownerOrNull is null;
        if (attachedHere)
        {
            replacement.Attach(owner);
        }
        else if (!ReferenceEquals(replacement.ownerOrNull, owner))
        {
            throw new InvalidOperationException("The replacement component belongs to another GameObject.");
        }
        Guid persistentID = previous.identity.persistentID;
        try
        {
            if (m_types.TryGetComponent(replacement.GetType(), out SceneComponentTypeDescriptor? replacementDescriptor))
            {
                replacement.lifecyclePhases = replacementDescriptor!.behaviorPhases;
            }
            _ = previous.ReleaseIdentityForReplacement();
            replacement.RegisterIdentity(persistentID);
            m_store.ReplaceComponent(previous, replacement, replacementRuntimeTypeID);
            m_systems.NotifyGameBehaviorStructureChanged();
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
                "Component hot-reload replacement failed and its identity rollback was incomplete.",
                new AggregateException([exception, .. rollbackFailures])
            );
        }
    }

    internal void ReplaceSystemForReload(
        GameSystem previous,
        GameSystem replacement,
        int replacementRuntimeTypeID
    ) => m_systems.ReplaceForReload(previous, replacement, replacementRuntimeTypeID);

    internal void SetSourceAsset(AssetObject sourceAsset)
    {
        ArgumentNullException.ThrowIfNull(sourceAsset);
        m_sourceAsset = sourceAsset;
    }

    internal void PrepareRestoreTarget(Guid persistentID)
    {
        EnsureNotDestroyed();
        if (identity.persistentID != persistentID)
        {
            throw new InvalidOperationException(
                $"Scene identity '{identity.persistentID}' does not match serialized identity '{persistentID}'."
            );
        }

        foreach (GameSystem system in GetSystems().ToArray())
        {
            RemoveSystem(system);
        }
        GameObject[] objects = GetObjects().ToArray();
        for (int i = 0; i < objects.Length; i++)
        {
            if (objects[i].isRuntimeValid)
            {
                DestroyObject(objects[i]);
            }
        }
    }

    internal void SetActive(
        GameObject gameObject,
        bool active
    ) {
        EnsureOwned(gameObject);
        if (gameObject.activeSelf != active)
        {
            m_metadataRevision++;
        }
        m_activation.SetActive(gameObject, active);
        m_systems.NotifyHierarchyActivationChanged();
    }

    internal void RecomputeActiveSubtree(GameObject gameObject)
    {
        if (Contains(gameObject))
        {
            m_activation.RecomputeSubtree(gameObject);
            m_systems.NotifyHierarchyActivationChanged();
        }
    }

    internal void NotifyGameBehaviorActivationChanged(GameBehavior behavior)
    {
        ArgumentNullException.ThrowIfNull(behavior);
        if (behavior.ownerOrNull is GameObject owner && Contains(owner))
        {
            m_systems.NotifyGameBehaviorActivationChanged(behavior);
        }
    }

    internal void NotifyGameSystemActivationChanged(GameSystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (ReferenceEquals(system.ownerScene, this))
        {
            m_systems.NotifyGameSystemActivationChanged(system);
        }
    }

    internal void SetParent(
        Transform transform,
        Transform? parent,
        bool worldPositionStays
    ) {
        EnsureOwned(transform.gameObject);
        m_hierarchy.SetParent(transform, parent, worldPositionStays);
    }

    internal int GetSiblingIndex(Transform transform)
    {
        EnsureOwned(transform.gameObject);
        return m_hierarchy.GetSiblingIndex(transform);
    }

    internal void SetSiblingIndex(
        Transform transform,
        int siblingIndex
    ) {
        EnsureOwned(transform.gameObject);
        m_hierarchy.SetSiblingIndex(transform, siblingIndex);
    }

    internal void TransferObjectTo(
        GameObject gameObject,
        GameScene destination
    ) {
        EnsureOwned(gameObject);
        ArgumentNullException.ThrowIfNull(destination);
        destination.EnsureNotDestroyed();
        if (ReferenceEquals(this, destination))
        {
            return;
        }
        if (m_store.isExecuting || m_store.hasPendingChanges
            || destination.m_store.isExecuting || destination.m_store.hasPendingChanges
        ) {
            throw new InvalidOperationException(
                "A GameObject cannot move between scenes during a scene execution phase or while structural changes are pending."
            );
        }

        Transform rootTransform = gameObject.transform;
        Transform? previousParent = rootTransform.parent;
        int previousSiblingIndex = rootTransform.siblingIndex;
        GameObject[] subtree = EnumerateSubtree(rootTransform).ToArray();
        var components = new Dictionary<GameObject, GameBehavior[]>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < subtree.Length; i++)
        {
            components.Add(subtree[i], m_store.GetComponents(subtree[i]).ToArray());
        }

        if (previousParent is not null)
        {
            m_hierarchy.SetParent(rootTransform, parent: null, worldPositionStays: true);
        }
        m_hierarchy.Unregister(rootTransform);

        int transferredCount = 0;
        bool registeredDestinationHierarchy = false;
        try
        {
            for (int i = 0; i < subtree.Length; i++)
            {
                GameObject current = subtree[i];
                _ = m_store.RemoveObject(current);
                destination.m_store.AddObject(current);
                transferredCount++;
                GameBehavior[] attached = components[current];
                for (int componentIndex = 0; componentIndex < attached.Length; componentIndex++)
                {
                    GameBehavior component = attached[componentIndex];
                    destination.m_store.AddComponent(
                        current,
                        component,
                        m_types.GetComponent(component.GetType()),
                        allowsMultiple: true
                    );
                }
                current.SetSceneDirect(destination);
            }

            destination.m_hierarchy.Register(rootTransform);
            registeredDestinationHierarchy = true;
            destination.m_activation.RecomputeSubtree(gameObject);
        }
        catch
        {
            if (registeredDestinationHierarchy)
            {
                destination.m_hierarchy.Unregister(rootTransform);
            }
            for (int i = transferredCount - 1; i >= 0; i--)
            {
                GameObject current = subtree[i];
                _ = destination.m_store.RemoveObject(current);
                m_store.AddObject(current);
                GameBehavior[] attached = components[current];
                for (int componentIndex = 0; componentIndex < attached.Length; componentIndex++)
                {
                    GameBehavior component = attached[componentIndex];
                    m_store.AddComponent(
                        current,
                        component,
                        m_types.GetComponent(component.GetType()),
                        allowsMultiple: true
                    );
                }
                current.SetSceneDirect(this);
            }

            m_hierarchy.Register(rootTransform);
            if (previousParent is not null)
            {
                m_hierarchy.SetParent(rootTransform, previousParent, worldPositionStays: true);
            }
            m_hierarchy.SetSiblingIndex(rootTransform, previousSiblingIndex);
            m_activation.RecomputeSubtree(gameObject);
            throw;
        }
    }

    internal GameObject CreateObject(
        string name,
        Guid? persistentID,
        Guid? transformPersistentID,
        bool invokeReset,
        Transform? parent = null,
        Vector3? localPosition = null,
        string tag = GameObject.DEFAULT_TAG,
        GameLayer layer = default
    ) {
        EnsureCanRegisterMember();
        if (parent is not null)
        {
            EnsureOwned(parent.gameObject);
        }
        using IDisposable? publication = localPosition.HasValue ? BeginExecutionPhase() : null;
        var gameObject = new GameObject(this, name);
        gameObject.RegisterIdentity(persistentID);
        try
        {
            m_store.AddObject(gameObject);
            AddComponent(gameObject, typeof(Transform), transformPersistentID, invokeReset);
            if (localPosition is { } position)
            {
                gameObject.tag = tag;
                gameObject.layer = layer;
                gameObject.transform.localPosition = position;
            }
            if (parent is not null)
            {
                SetParent(gameObject.transform, parent, worldPositionStays: false);
            }
            return gameObject;
        }
        catch
        {
            if (Contains(gameObject))
            {
                DestroyObject(gameObject);
            }
            else if (!gameObject.isDestroyed)
            {
                gameObject.DestroyDirect();
            }
            throw;
        }
    }

    internal void Load(SceneWorld ownerWorld)
    {
        ArgumentNullException.ThrowIfNull(ownerWorld);
        EnsureNotDestroyed();
        if (m_isLoaded)
        {
            throw new InvalidOperationException($"Scene '{m_name}' is already loaded.");
        }
        m_ownerWorld = ownerWorld;
        m_isLoaded = true;
        m_systems.NotifyHierarchyActivationChanged();
    }

    internal void Unload()
    {
        if (isDestroyed || m_isUnloading)
        {
            return;
        }

        EnsureIdentityDomain();
        m_isUnloading = true;
        m_isLoaded = false;
        m_ownerWorld = null;
        Exception? firstException = null;
        GameObject[] objects = [.. m_store.GetOwnedObjects()];
        for (int i = 0; i < objects.Length; i++)
        {
            try
            {
                if (Contains(objects[i]))
                {
                    DestroyObject(objects[i]);
                }
            }
            catch (Exception exception)
            {
                firstException ??= exception;
            }
        }

        try
        {
            m_systems.Clear();
        }
        catch (Exception exception)
        {
            firstException ??= exception;
        }
        m_hierarchy.Clear();
        m_store.Clear();
        m_sourceAsset = null;
        MarkDestroyed();
        if (firstException is not null)
        {
            throw new InvalidOperationException($"Scene '{m_name}' encountered an error while unloading.", firstException);
        }
    }

    internal void FixedUpdate(float fixedDeltaTime)
    {
        if (canDispatch)
        {
            m_systems.FixedUpdate();
        }
    }

    internal void Update(float deltaTime)
    {
        if (canDispatch)
        {
            m_systems.Update();
        }
    }

    internal void LateUpdate(float deltaTime)
    {
        if (canDispatch)
        {
            m_systems.LateUpdate();
        }
    }

    internal void EnsureIdentityDomain()
    {
        if (!IdentityAllocator.hasCurrent || identity.runtimeIdentity?.domainID != IdentityAllocator.current.domainID)
        {
            throw new InvalidOperationException($"Changing identity registrations for scene '{m_name}' requires its owning session.");
        }
    }

    internal void EnsureCanRegisterMember()
    {
        EnsureNotDestroyed();
        EnsureIdentityDomain();
        if (m_isUnloading)
        {
            throw new InvalidOperationException($"Cannot register members while scene '{m_name}' is unloading.");
        }
    }

    private void EnsureOwned(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        EnsureNotDestroyed();
        if (!m_store.Contains(gameObject))
        {
            throw new InvalidOperationException($"GameObject does not belong to scene '{m_name}'.");
        }
    }

    private void EnsureNotDestroyed()
    {
        if (isDestroyed)
        {
            throw new InvalidOperationException($"Scene '{m_name}' has been destroyed and cannot be reused.");
        }
    }

    private static IEnumerable<GameObject> EnumerateSubtree(Transform root)
    {
        yield return root.gameObject;
        IReadOnlyList<Transform> children = root.children;
        for (int i = 0; i < children.Count; i++)
        {
            foreach (GameObject descendant in EnumerateSubtree(children[i]))
            {
                yield return descendant;
            }
        }
    }
}
