using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Assets;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene.Components;
using Inno.Scripting.Api;

namespace Inno.Scene;

/// <summary>
/// Owns the loaded scene set and lifecycle state for one isolated runtime session.
/// </summary>
public sealed partial class SceneWorld : IDisposable
{
    private readonly List<GameScene> m_loadedScenes = [];
    private readonly IdentityAllocator m_identities;
    private readonly SceneTypeCatalog m_types;
    private SerializationRegistry? m_prefabSerialization;
    private IAssetReferenceResolver? m_prefabAssets;
    private GameScene? m_activeScene;
    private GameScene? m_preparingScene;
    private GameScene[]? m_loadedSceneSnapshot;
    private int m_lifecycleSuspensions;
    private bool m_isChangingSceneSet;
    private bool m_disposed;

    /// <summary>
    /// Creates an empty scene world bound to one session identity allocator.
    /// </summary>
    /// <param name="identities">
    /// The allocator that owns identities for scenes and their elements.
    /// </param>
    /// <param name="types">
    /// The host type catalog used to derive scene component and system generations.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="identities"/> is null.
    /// </exception>
    public SceneWorld(
        IdentityAllocator identities,
        TypeCatalog types
    ) {
        ArgumentNullException.ThrowIfNull(identities);
        m_identities = identities;
        ArgumentNullException.ThrowIfNull(types);
        m_types = new SceneTypeCatalog(types);
    }

    /// <summary>
    /// Gets the scene currently selected for unqualified scene operations.
    /// </summary>
    public GameScene? activeScene => m_activeScene;

    /// <summary>
    /// Gets whether this world contains an active scene.
    /// </summary>
    public bool hasActiveScene => m_activeScene is not null;

    /// <summary>
    /// Gets an immutable snapshot of loaded scenes in hierarchy order.
    /// </summary>
    public IReadOnlyList<GameScene> loadedScenes => Array.AsReadOnly(GetLoadedSceneSnapshot());

    /// <summary>
    /// Binds the session-owned serialization and asset generations used by scene prefab instances.
    /// </summary>
    /// <param name="serialization">
    /// The active serialization registry for this session.
    /// </param>
    /// <param name="assets">
    /// The asset resolver that owns prefab dependencies.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The binding was already configured.
    /// </exception>
    [ScriptingApiIgnore]
    public void ConfigurePrefabInstantiation(
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        EnsureActive();
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        if (m_prefabSerialization is not null)
        {
            throw new InvalidOperationException("Prefab instantiation is already configured for this scene world.");
        }
        m_prefabSerialization = serialization;
        m_prefabAssets = assets;
    }

    /// <summary>
    /// Resolves a live scene object by its persistent identity within this world.
    /// </summary>
    /// <typeparam name="TObject">
    /// The required scene object contract.
    /// </typeparam>
    /// <param name="persistentID">
    /// The persistent identity to resolve.
    /// </param>
    /// <returns>
    /// The compatible registration, or <see langword="null"/> when this session has no matching registration.
    /// </returns>
    /// <remarks>
    /// Registration is also available during scene and prefab reconstruction. Use <see cref="FindCommitted{TObject}(Guid)"/>
    /// to limit gameplay observation to published scene members.
    /// </remarks>
    public TObject? Find<TObject>(Guid persistentID)
        where TObject : IdentityObject
            => m_identities.Get<TObject>(persistentID);

    /// <summary>
    /// Resolves a committed scene element in this session by its persistent identity.
    /// </summary>
    /// <typeparam name="TObject">
    /// The required scene element type.
    /// </typeparam>
    /// <param name="persistentID">
    /// The durable identity to resolve in this session.
    /// </param>
    /// <returns>
    /// The current compatible element, or <see langword="null"/> when it is unavailable or uncommitted.
    /// </returns>
    /// <remarks>
    /// Call on the owning session thread. Use the result only while its registration and membership remain valid.
    /// Persistent lookup can resolve a replacement after reload. Capture its runtime identity to bind one live registration.
    /// </remarks>
    public TObject? FindCommitted<TObject>(Guid persistentID)
        where TObject : EngineObject
            => GetCommitted(m_identities.Get<TObject>(persistentID));

    /// <summary>
    /// Resolves a committed scene element by its exact live registration in this session.
    /// </summary>
    /// <typeparam name="TObject">
    /// The required scene element type.
    /// </typeparam>
    /// <param name="runtimeIdentity">
    /// The generation-safe identity captured in this session.
    /// </param>
    /// <returns>
    /// The matching live element, or <see langword="null"/> for a stale, foreign or uncommitted identity.
    /// </returns>
    /// <remarks>
    /// Call on the owning session thread. Read and copy any required fields in the current session phase.
    /// The returned element is live and its fields are not a frame snapshot.
    /// </remarks>
    public TObject? FindCommitted<TObject>(RuntimeIdentity runtimeIdentity)
        where TObject : EngineObject
            => GetCommitted(m_identities.Get<TObject>(runtimeIdentity));

    /// <summary>
    /// Binds this world and its identity allocator to the current asynchronous execution context.
    /// </summary>
    /// <returns>
    /// A strict last-in-first-out execution scope owned by the caller.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this world has been disposed.
    /// </exception>
    public IDisposable EnterScope()
    {
        EnsureActive();
        IDisposable identityScope = m_identities.EnterScope();
        return new Scope(ExecutionBindingManager.instance.Enter<BindingKey, SceneWorld>(this), identityScope);
    }

    /// <summary>
    /// Suspends scene lifecycle dispatch while the world owner prepares its initial state.
    /// </summary>
    /// <returns>
    /// A lease that allows queued activation on subsequent frame dispatch once all suspensions are released.
    /// </returns>
    [ScriptingApiIgnore]
    public IDisposable SuspendLifecycle()
    {
        EnsureActive();
        m_lifecycleSuspensions++;
        return new LifecycleSuspension(this);
    }

    /// <summary>
    /// Updates a suspended presentation scene from its simulation owner's serialized snapshot.
    /// </summary>
    /// <param name="scene">
    /// The loaded presentation scene. Members keep their live identities when the graph can be refreshed in place.
    /// </param>
    /// <param name="snapshot">
    /// Serialized state for the same persistent scene.
    /// </param>
    /// <param name="serialization">
    /// The active serialization registry of the presentation owner.
    /// </param>
    /// <param name="context">
    /// The asset and reference resolution services for this world.
    /// </param>
    /// <remarks>
    /// Retire the presentation if restoration fails. Structural replacements invalidate previous member addresses.
    /// </remarks>
    [ScriptingApiIgnore]
    public void RefreshPresentation(
        GameScene scene,
        ReadOnlySpan<byte> snapshot,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        EnsureActive();
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(context);
        if (canDispatchLifecycle || !m_loadedScenes.Contains(scene))
        {
            throw new InvalidOperationException("Presentation requires a loaded scene with lifecycle dispatch suspended.");
        }
        using IDisposable scope = EnterScope();
        serialization.Restore(scene, snapshot, context.With(new GameSceneConverter.Presentation(scene)));
    }

    /// <summary>
    /// Gets the hierarchy index of a loaded scene.
    /// </summary>
    /// <param name="scene">
    /// The loaded scene to locate.
    /// </param>
    /// <returns>
    /// The zero-based hierarchy index.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the scene is not loaded by this world.
    /// </exception>
    public int GetSceneIndex(GameScene scene)
    {
        EnsureActive();
        ArgumentNullException.ThrowIfNull(scene);
        int index = m_loadedScenes.IndexOf(scene);
        return index >= 0
               ? index
               : throw new InvalidOperationException("Only a loaded scene has a hierarchy index.");
    }

    /// <summary>
    /// Moves a loaded scene to a hierarchy index without changing the active scene.
    /// </summary>
    /// <param name="scene">
    /// The loaded scene to move.
    /// </param>
    /// <param name="sceneIndex">
    /// The requested zero-based hierarchy index.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the scene is not loaded by this world.
    /// </exception>
    public void SetSceneIndex(
        GameScene scene,
        int sceneIndex
    ) {
        EnsureSceneSetCanChange();
        ArgumentNullException.ThrowIfNull(scene);
        int currentIndex = m_loadedScenes.IndexOf(scene);
        if (currentIndex < 0)
        {
            throw new InvalidOperationException("Only a loaded scene can be reordered.");
        }
        int targetIndex = Math.Clamp(sceneIndex, 0, m_loadedScenes.Count - 1);
        if (currentIndex == targetIndex)
        {
            return;
        }
        m_loadedScenes.RemoveAt(currentIndex);
        m_loadedScenes.Insert(targetIndex, scene);
        InvalidateSnapshot();
    }

    /// <summary>
    /// Replaces the loaded set with one scene and makes it active.
    /// </summary>
    /// <param name="scene">
    /// The scene to load.
    /// </param>
    /// <remarks>
    /// A new scene is initialized before publication. Activation failure preserves the previous set. Failure
    /// retiring an old scene is reported after the new scene has become active.
    /// </remarks>
    public void LoadScene(GameScene scene)
    {
        EnsureSceneSetCanChange();
        ArgumentNullException.ThrowIfNull(scene);
        if (ReferenceEquals(m_activeScene, scene) && m_loadedScenes.Count == 1)
        {
            return;
        }

        using IDisposable scope = EnterScope();
        m_isChangingSceneSet = true;
        try
        {
            GameScene[] previous = GetLoadedSceneSnapshot();
            if (!m_loadedScenes.Contains(scene))
            {
                PrepareScene(scene, initialize: null);
            }

            m_loadedScenes.Clear();
            m_loadedScenes.Add(scene);
            m_activeScene = scene;
            InvalidateSnapshot();
            RetireScenes(previous, keep: scene);
        }
        finally
        {
            m_isChangingSceneSet = false;
        }
    }

    /// <summary>
    /// Loads a scene alongside the existing scene set.
    /// </summary>
    /// <param name="scene">
    /// The scene to load additively.
    /// </param>
    /// <param name="makeActive">
    /// Whether the loaded scene becomes active.
    /// </param>
    /// <param name="initialize">
    /// Optional synchronous initialization before publication and activation callbacks. The scene must be unloaded;
    /// edit its members without loading it elsewhere or retaining it. Failure destroys the candidate and preserves
    /// previously loaded scenes. The callback runs in the target world's execution scope. A successful candidate
    /// becomes visible through loaded-scene and committed-member queries after activation returns.
    /// </param>
    public void LoadSceneAdditive(
        GameScene scene,
        bool makeActive = true,
        Action<GameScene>? initialize = null
    ) {
        EnsureSceneSetCanChange();
        ArgumentNullException.ThrowIfNull(scene);
        if (m_loadedScenes.Contains(scene))
        {
            if (initialize is not null)
            {
                throw new InvalidOperationException("Initial state requires an unloaded scene candidate.");
            }
        }
        else
        {
            using IDisposable scope = EnterScope();
            m_isChangingSceneSet = true;
            try
            {
                PrepareScene(scene, initialize);
                m_loadedScenes.Add(scene);
                InvalidateSnapshot();
            }
            finally
            {
                m_isChangingSceneSet = false;
            }
        }
        if (makeActive || m_activeScene is null)
        {
            m_activeScene = scene;
        }
    }

    /// <summary>
    /// Creates and loads a new active scene.
    /// </summary>
    /// <param name="name">
    /// The initial scene display name.
    /// </param>
    /// <returns>
    /// The newly created and loaded scene.
    /// </returns>
    public GameScene LoadNewScene(string name = "Untitled Scene")
    {
        EnsureSceneSetCanChange();
        using IDisposable scope = EnterScope();
        var scene = new GameScene(m_types, name, persistentID: null);
        LoadScene(scene);
        return scene;
    }

    /// <summary>
    /// Creates and additively loads a new scene.
    /// </summary>
    /// <param name="name">
    /// The initial scene display name.
    /// </param>
    /// <param name="makeActive">
    /// Whether the new scene becomes active.
    /// </param>
    /// <returns>
    /// The newly created and loaded scene.
    /// </returns>
    public GameScene LoadNewSceneAdditive(
        string name = "Untitled Scene",
        bool makeActive = true
    ) {
        EnsureSceneSetCanChange();
        using IDisposable scope = EnterScope();
        var scene = new GameScene(m_types, name, persistentID: null);
        LoadSceneAdditive(scene, makeActive);
        return scene;
    }

    /// <summary>
    /// Makes one loaded scene active without changing the loaded set.
    /// </summary>
    /// <param name="scene">
    /// The loaded scene to activate.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the scene is not loaded by this world.
    /// </exception>
    public void SetActiveScene(GameScene scene)
    {
        EnsureSceneSetCanChange();
        ArgumentNullException.ThrowIfNull(scene);
        if (!m_loadedScenes.Contains(scene))
        {
            throw new InvalidOperationException("Only a loaded scene can become active.");
        }
        m_activeScene = scene;
    }

    /// <summary>
    /// Moves a live object subtree between two scenes loaded by this world.
    /// </summary>
    /// <param name="gameObject">
    /// The live root object to move.
    /// </param>
    /// <param name="destination">
    /// The loaded destination scene.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when either scene is not loaded or the object is not live.
    /// </exception>
    public void MoveGameObjectToScene(
        GameObject gameObject,
        GameScene destination
    ) {
        EnsureSceneSetCanChange();
        ArgumentNullException.ThrowIfNull(gameObject);
        ArgumentNullException.ThrowIfNull(destination);
        if (!gameObject.isRuntimeValid)
        {
            throw new InvalidOperationException("Only a live GameObject can move between scenes.");
        }
        GameScene source = gameObject.scene;
        if (!m_loadedScenes.Contains(source) || !m_loadedScenes.Contains(destination))
        {
            throw new InvalidOperationException("Both source and destination scenes must be loaded by this world.");
        }
        if (!ReferenceEquals(source, destination))
        {
            source.TransferObjectTo(gameObject, destination);
        }
    }

    /// <summary>
    /// Unloads the active scene when one exists.
    /// </summary>
    public void UnloadActiveScene()
    {
        EnsureActive();
        if (m_activeScene is GameScene scene)
        {
            UnloadScene(scene);
        }
    }

    /// <summary>
    /// Unloads one scene and selects another loaded scene when necessary.
    /// </summary>
    /// <param name="scene">
    /// The scene to unload.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the scene was loaded by this world; otherwise, <see langword="false"/>.
    /// </returns>
    public bool UnloadScene(GameScene scene)
    {
        EnsureSceneSetCanChange();
        ArgumentNullException.ThrowIfNull(scene);
        if (!m_loadedScenes.Remove(scene))
        {
            return false;
        }
        InvalidateSnapshot();
        if (ReferenceEquals(m_activeScene, scene))
        {
            m_activeScene = m_loadedScenes.Count > 0 ? m_loadedScenes[^1] : null;
        }

        using IDisposable scope = EnterScope();
        m_isChangingSceneSet = true;
        try
        {
            scene.Unload();
        }
        finally
        {
            m_isChangingSceneSet = false;
        }
        return true;
    }

    /// <summary>
    /// Unloads every scene while preserving the first lifecycle failure.
    /// </summary>
    public void UnloadAllScenes()
    {
        EnsureSceneSetCanChange();
        GameScene[] previous = GetLoadedSceneSnapshot();
        m_loadedScenes.Clear();
        InvalidateSnapshot();
        m_activeScene = null;

        using IDisposable scope = EnterScope();
        m_isChangingSceneSet = true;
        try
        {
            RetireScenes(previous, keep: null);
        }
        finally
        {
            m_isChangingSceneSet = false;
        }
    }

    /// <summary>
    /// Advances fixed-step lifecycle callbacks for every loaded scene.
    /// </summary>
    /// <param name="fixedDeltaTime">
    /// The fixed simulation interval in seconds.
    /// </param>
    public void FixedUpdate(float fixedDeltaTime)
    {
        EnsureActive();
        GameScene[] scenes = GetLoadedSceneSnapshot();
        for (int index = 0; index < scenes.Length; index++)
        {
            scenes[index].FixedUpdate(fixedDeltaTime);
        }
    }

    /// <summary>
    /// Advances variable-step lifecycle callbacks for every loaded scene.
    /// </summary>
    /// <param name="deltaTime">
    /// The elapsed frame time in seconds.
    /// </param>
    public void Update(float deltaTime)
    {
        EnsureActive();
        GameScene[] scenes = GetLoadedSceneSnapshot();
        for (int index = 0; index < scenes.Length; index++)
        {
            scenes[index].Update(deltaTime);
        }
    }

    /// <summary>
    /// Advances late lifecycle callbacks for every loaded scene.
    /// </summary>
    /// <param name="deltaTime">
    /// The elapsed frame time in seconds.
    /// </param>
    public void LateUpdate(float deltaTime)
    {
        EnsureActive();
        GameScene[] scenes = GetLoadedSceneSnapshot();
        for (int index = 0; index < scenes.Length; index++)
        {
            scenes[index].LateUpdate(deltaTime);
        }
    }

    /// <summary>
    /// Unloads every scene and permanently releases this world.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        using IDisposable scope = EnterScope();
        EnsureSceneSetCanChange();
        try
        {
            UnloadAllScenes();
        }
        finally
        {
            m_types.Dispose();
            m_disposed = true;
        }
    }

    /// <summary>
    /// Gets the active world bound to the current asynchronous execution context.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the caller is outside a scene execution scope.
    /// </exception>
    internal static SceneWorld current
    {
        get
        {
            SceneWorld world = ExecutionBindingManager.instance.Resolve<BindingKey, SceneWorld>();
            if (world.m_disposed)
            {
                throw new ObjectDisposedException(nameof(SceneWorld));
            }
            return world;
        }
    }

    internal SceneTypeCatalog typeCatalog => m_types;

    internal bool canDispatchLifecycle => m_lifecycleSuspensions == 0;

    internal GameObject InstantiatePrefab(
        PrefabAsset prefab,
        GameScene scene,
        Transform? parent
    ) {
        EnsureActive();
        ArgumentNullException.ThrowIfNull(prefab);
        ArgumentNullException.ThrowIfNull(scene);
        if (!m_loadedScenes.Contains(scene) && !(ReferenceEquals(m_preparingScene, scene) && scene.canDispatch))
        {
            throw new InvalidOperationException("A prefab can only be instantiated into a loaded scene in the current world.");
        }
        SerializationRegistry serialization = m_prefabSerialization
            ?? throw new InvalidOperationException("The current scene world has no prefab serialization context.");
        IAssetReferenceResolver assets = m_prefabAssets
                                         ?? throw new InvalidOperationException("The current scene world has no prefab asset resolver.");
        using IDisposable scope = EnterScope();
        return prefab.Instantiate(scene, serialization, assets, parent);
    }

    private TObject? GetCommitted<TObject>(TObject? target)
        where TObject : EngineObject
    {
        if (target is null || target.isDestroyed)
        {
            return null;
        }

        GameScene? scene = target switch
        {
            GameScene owner => owner,
            GameObject gameObject when gameObject.isRuntimeValid && gameObject.scene.ContainsCommitted(gameObject)
                => gameObject.scene,
            GameComponent component when component.ownerOrNull is { isRuntimeValid: true } owner
                                         && owner.scene.ContainsCommitted(component) => owner.scene,
            GameSystem system when system.ownerScene is { } owner && owner.Contains(system) => owner,
            _ => null
        };
        return scene is not null && m_loadedScenes.Contains(scene) ? target : null;
    }

    private void PrepareScene(
        GameScene scene,
        Action<GameScene>? initialize
    ) {
        if (scene.isLoaded || !scene.CanLoadFrom(m_types)
            || scene.identity.runtimeIdentity is not RuntimeIdentity registration
            || !ReferenceEquals(m_identities.Get<GameScene>(registration), scene)
        ) {
            throw new InvalidOperationException($"Scene '{scene.name}' must be live and unloaded in the target scene world.");
        }

        m_preparingScene = scene;
        try
        {
            initialize?.Invoke(scene);
            scene.Load(this);
        }
        catch (Exception failure)
        {
            try
            {
                scene.Unload();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Scene preparation and candidate cleanup failed.", failure, cleanupFailure);
            }
            throw;
        }
        finally
        {
            m_preparingScene = null;
        }
    }

    private void EnsureSceneSetCanChange()
    {
        EnsureActive();
        if (m_isChangingSceneSet)
        {
            throw new InvalidOperationException("The scene set cannot change during scene activation or retirement.");
        }
    }

    private GameScene[] GetLoadedSceneSnapshot() => m_loadedSceneSnapshot ??= [.. m_loadedScenes];

    private void InvalidateSnapshot() => m_loadedSceneSnapshot = null;

    private void EnsureActive() => ObjectDisposedException.ThrowIf(m_disposed, this);

    private static void RetireScenes(
        GameScene[] scenes,
        GameScene? keep
    ) {
        Exception? firstException = null;
        for (int index = scenes.Length - 1; index >= 0; index--)
        {
            if (ReferenceEquals(scenes[index], keep))
            {
                continue;
            }
            try
            {
                scenes[index].Unload();
            }
            catch (Exception exception)
            {
                firstException ??= exception;
            }
        }
        if (firstException is not null)
        {
            throw new InvalidOperationException("One or more scenes failed while unloading.", firstException);
        }
    }

    private sealed class LifecycleSuspension(SceneWorld world) : IDisposable
    {
        private bool m_disposed;

        /// <summary>
        /// Releases this suspension without running scene callbacks on the caller's stack.
        /// </summary>
        public void Dispose()
        {
            if (!m_disposed)
            {
                world.m_lifecycleSuspensions--;
                m_disposed = true;
            }
        }
    }

    private sealed class Scope(
        IDisposable worldScope,
        IDisposable identityScope
    ) : IDisposable
    {
        private bool m_disposed;

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        public void Dispose()
        {
            if (m_disposed)
            {
                return;
            }
            worldScope.Dispose();
            identityScope.Dispose();
            m_disposed = true;
        }
    }

    private sealed class BindingKey;
}
