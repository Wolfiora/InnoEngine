using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scripting;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

/// <summary>
/// Tracks editor scene documents, their source paths, and serialized dirty state.
/// </summary>
[EditorModule("scene-workspace", order: 200)]
internal sealed partial class EditorSceneWorkspace :
    EditorModule,
    IEditorGameScenePresentation,
    IEditorSceneWorkspace,
    IEditorScenePlayMode,
    IEditorReloadParticipant
{
    private const double DIRTY_REFRESH_SECONDS = 0.1;
    private const string SCENE_EXTENSION = ".iscene";
    private const string PREFAB_EXTENSION = ".iprefab";
    private readonly SceneContentSource m_sceneContentSource = new();

    private readonly Dictionary<Guid, SceneDocument> m_documents = [];
    private readonly ConcurrentQueue<AssetChange> m_sourceChanges = new();
    private readonly AssetPipeline m_assets;
    private readonly EditorSceneDiagnosticPublisher m_diagnostics = new();
    private readonly EditorReloadCoordinator m_reloads;
    private readonly Logger m_log;
    private readonly RuntimeSession m_runtimeSession;
    private readonly SceneStateDiagnosticPublisher m_statePublisher = new();
    private readonly SceneStateDiagnosticTracker m_sceneStateDiagnostics;
    private readonly SerializationRegistry m_serialization;
    private readonly IProjectSettingsLookup m_settings;
    private readonly IEditorSelectionCoordinator? m_selection;
    private readonly TypeCatalog m_types;

    private bool m_isAttached;
    private bool m_retired;
    private bool m_isPreparingPlayMode;
    private PlayModeLease? m_playModeSession;
    private IDisposable? m_reloadIntegration;
    private IDisposable? m_reloadRegistration;
    private string[]? m_pendingScenePaths;
    private string m_pendingActivePath = string.Empty;
    private long m_nextRestoreAttemptTimestamp;
    private long m_waitingTypeCatalogVersion = -1;

    /// <summary>
    /// Creates a scene workspace and optionally enables editor selection coordination.
    /// </summary>
    /// <param name="runtimeSession">
    /// The Edit session whose runtime-owned coroutines are retired during script generation changes.
    /// </param>
    /// <param name="assets">
    /// The authoring asset pipeline that owns scene and prefab documents.
    /// </param>
    /// <param name="settings">
    /// The read-only effective project settings whose current project identity scopes asset discovery.
    /// </param>
    /// <param name="types">
    /// The host-owned type catalog that resolves scene element generations.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry used for scene snapshots and history state.
    /// </param>
    /// <param name="reloads">
    /// The host-owned coordinator for atomic editor generation transitions.
    /// </param>
    /// <param name="logs">
    /// The application log router used for scene workspace diagnostics.
    /// </param>
    /// <param name="selection">
    /// The active editor selection coordinator, or <see langword="null"/> when selection is not hosted.
    /// </param>
    internal EditorSceneWorkspace(
        RuntimeSession runtimeSession,
        AssetPipeline assets,
        IProjectSettingsLookup settings,
        TypeCatalog types,
        SerializationRegistry serialization,
        EditorReloadCoordinator reloads,
        LogRouter logs,
        IEditorSelectionCoordinator? selection = null
    ) {
        ArgumentNullException.ThrowIfNull(runtimeSession);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(reloads);
        this.references = new SceneReferenceIndex(this);
        this.compensation = new SceneHistoryCompensation(this);
        m_runtimeSession = runtimeSession;
        m_assets = assets;
        m_types = types;
        m_serialization = serialization;
        m_settings = settings;
        _ = projectID;
        m_reloads = reloads;
        ArgumentNullException.ThrowIfNull(logs);
        m_log = logs.CreateLogger<EditorSceneWorkspace>();
        m_selection = selection;
        m_sceneStateDiagnostics = new SceneStateDiagnosticTracker(runtimeSession.scenes, types, m_statePublisher);
    }

    /// <summary>
    /// Gets all scenes currently available to editor features.
    /// </summary>
    public IReadOnlyList<GameScene> scenes => world.loadedScenes;

    /// <summary>
    /// Gets the active scene, or <see langword="null"/> when the workspace contains no scenes.
    /// </summary>
    public GameScene? activeScene => world.activeScene;

    /// <summary>
    /// Gets whether the loaded scenes represent editable documents that may be persisted.
    /// </summary>
    public bool canPersist => !m_retired && !m_isPreparingPlayMode && m_playModeSession is null;

    /// <summary>
    /// Checks whether the presented scene can be changed without writing to a read-only source.
    /// </summary>
    /// <param name="scene">
    /// The scene consumed by can edit; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> for a Project scene or a transient scene in the current Edit or
    /// isolated Play world. Play changes remain in the runtime copy and are discarded on stop.
    /// </returns>
    public bool CanEdit(GameScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (m_retired || m_isPreparingPlayMode || scene.isDestroyed || !scene.isLoaded
            || !world.loadedScenes.Any(candidate => ReferenceEquals(candidate, scene))
        ) {
            return false;
        }
        if (m_playModeSession is PlayModeLease playModeSession)
        {
            if (!playModeSession.TryGetSnapshot(scene.identity.persistentID, out SceneDocumentSnapshot snapshot))
            {
                return true;
            }
            return string.IsNullOrEmpty(snapshot.sourcePath)
                   || AssetPath.Parse(snapshot.sourcePath).source == AssetSourceID.project;
        }
        return !m_documents.TryGetValue(scene.identity.persistentID, out SceneDocument? document)
               || string.IsNullOrEmpty(document.sourcePath)
               || AssetPath.Parse(document.sourcePath).source == AssetSourceID.project;
    }

    /// <summary>
    /// Captures the scene set that represents the game for the current Editor frame.
    /// </summary>
    /// <returns>
    /// A coherent snapshot of the Edit world before Play commits, the isolated Play world while it is
    /// active, or the Edit world again after the Play lease has been released.
    /// </returns>
    public ContentReadScope Capture()
    {
        SceneWorld presentedWorld = world;
        GameScene[] scenes = presentedWorld.loadedScenes
            .Where(static scene => !scene.isDestroyed)
            .ToArray();
        GameScene? activeScene = presentedWorld.activeScene;
        if (activeScene is { isDestroyed: true }
            || activeScene is not null && !scenes.Contains(activeScene)
        ) {
            activeScene = null;
        }
        return m_sceneContentSource.CreateScope(scenes, activeScene);
    }

    /// <inheritdoc/>
    public bool ContainsActiveSceneComponent(
        ContentReadScope content,
        Type componentType
    ) {
        EnsureAvailable();
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(componentType);
        if (content.activeContent is not Guid id || !content.TryGetValue(id, out GameScene? scene) || scene is null)
        {
            return false;
        }
        return scene.GetObjects().Any(owner => owner.GetComponents().Any(componentType.IsInstanceOfType));
    }

    /// <summary>
    /// Makes one loaded scene the active editor document without changing scene order.
    /// </summary>
    /// <param name="scene">
    /// The loaded scene to activate.
    /// </param>
    public void SetActiveScene(GameScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        using IDisposable scope = EnterSceneExecutionScope();
        world.SetActiveScene(scene);
    }

    void IEditorReloadParticipant.RefreshDiagnostics() => m_sceneStateDiagnostics.Reconcile(force: true);

    internal SceneReferenceIndex references { get; }

    internal SceneHistoryCompensation compensation { get; }

    internal SceneWorld world
    {
        get
        {
            EnsureAvailable();
            return m_playModeSession?.runtimeWorld ?? m_runtimeSession.scenes;
        }
    }

    internal SerializationRegistry serialization => m_serialization;

    internal IAssetReferenceResolver assets => m_assets;

    internal AssetPipeline pipeline => m_assets;

    internal TypeCatalog types => m_types;

    internal ProjectID projectID
    {
        get
        {
            ProjectID current = m_settings.Get<ProjectIdentitySettings>(ProjectIdentitySettings.settingID).id;
            return current.isValid
                   ? current
                   : throw new InvalidOperationException("The project identity setting is invalid; repair it in Project Settings.");
        }
    }

    /// <summary>
    /// Attaches the workspace to Asset Database changes and ensures an editable scene exists.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the active runtime.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        m_retired = false;
        var integration = new SceneReloadIntegration(m_runtimeSession, m_serialization, m_assets, m_statePublisher);
        m_reloadIntegration = m_reloads.Register(integration);
        try
        {
            m_reloadRegistration = m_reloads.Register(this);
            m_assets.changed += OnAssetDatabaseChanged;
            if (context.modules.TryGet(out IEditorAuthoring? scripting))
            {
                m_statePublisher.authoring = scripting!.authoring;
            }
            m_sceneStateDiagnostics.Reconcile(force: true);
            m_isAttached = true;
        }
        catch
        {
            Detach();
            throw;
        }
    }

    /// <summary>
    /// Refreshes source synchronization for loaded editor documents.
    /// </summary>
    /// <param name="context">
    /// The shared editor context containing current frame state.
    /// </param>
    protected override void OnUpdate(EditorContext context)
    {
        if (m_playModeSession is not null)
        {
            m_sceneStateDiagnostics.Reconcile();
            return;
        }
        TryRestorePendingScenes();
        Refresh();
    }

    /// <summary>
    /// Detaches the workspace from Asset Database changes and releases any scene it created for the editor.
    /// </summary>
    /// <param name="context">
    /// The shared editor context for the runtime being stopped.
    /// </param>
    protected override void OnStop(EditorContext context)
    {
        if (!m_isAttached)
        {
            return;
        }
        try
        {
            m_playModeSession?.Dispose();
        }
        finally
        {
            Detach();
            m_runtimeSession.scenes.UnloadAllScenes();
        }
    }

    /// <summary>
    /// Releases resources retained by this feature after it has stopped.
    /// </summary>
    protected override void OnDispose()
    {
        m_retired = true;
        m_diagnostics.Dispose();
    }

    internal IDisposable EnterSceneExecutionScope()
    {
        EnsureAvailable();
        return (m_playModeSession?.runtimeSession ?? m_runtimeSession).EnterExecutionScope();
    }

    internal TSceneObject? Find<TSceneObject>(Guid persistentID)
        where TSceneObject : IdentityObject
            => world.Find<TSceneObject>(persistentID);

    internal void DisposeUnattached()
    {
        m_playModeSession?.Dispose();
        ((IDisposable)this).Dispose();
    }

    /// <summary>
    /// Creates and loads a uniquely named unsaved scene alongside the currently loaded scenes.
    /// </summary>
    /// <returns>
    /// The newly created active scene.
    /// </returns>
    internal GameScene CreateScene()
    {
        using IDisposable scope = EnterSceneExecutionScope();
        string name = CreateUniqueSceneName(world.loadedScenes);
        GameScene scene = world.LoadNewSceneAdditive(name);
        if (canPersist)
        {
            m_documents.Add(scene.identity.persistentID, new SceneDocument(scene, string.Empty, Guid.Empty, []));
        }
        return scene;
    }

    /// <summary>
    /// Applies queued asset path changes to loaded scene documents and prefab instances.
    /// This method must be called from the editor main thread.
    /// </summary>
    internal void Refresh()
    {
        SynchronizeReplacedScenes();
        ApplyPendingSourceChanges();

        var synchronizedScenes = new HashSet<Guid>();
        foreach (SceneDocument document in m_documents.Values)
        {
            if (document.scene.isDestroyed)
            {
                continue;
            }
            Guid sceneID = document.scene.identity.persistentID;
            synchronizedScenes.Add(sceneID);
            try
            {
                SynchronizeSource(document.scene, document);
            }
            catch (Exception exception)
            {
                document.isDirty = true;
                if (m_diagnostics.PublishSynchronizationFailure(document.scene, exception))
                {
                    m_log.Write(LogLevel.Error, "Scene document synchronization failed: {0}", [exception]);
                }
            }
        }
        m_diagnostics.RetainSynchronizationTargets(synchronizedScenes);
        m_sceneStateDiagnostics.Reconcile();
    }

    /// <summary>
    /// Closes a loaded scene and removes its editor document state without deleting its source asset.
    /// </summary>
    /// <param name="scene">
    /// Loaded scene to close.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the scene was loaded and closed.
    /// </returns>
    internal bool CloseScene(GameScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.isDestroyed)
        {
            return false;
        }
        using IDisposable scope = EnterSceneExecutionScope();
        Guid sceneID = scene.identity.persistentID;
        bool closed = world.UnloadScene(scene);
        if (closed && canPersist)
        {
            m_documents.Remove(sceneID);
            m_diagnostics.ResolveSynchronization(sceneID);
            m_diagnostics.ResolveDirtyCheck(sceneID);
        }
        return closed;
    }

    /// <summary>
    /// Removes all tracked document state.
    /// </summary>
    internal void Clear()
    {
        m_documents.Clear();
        m_diagnostics.RetainSynchronizationTargets(new HashSet<Guid>());
        while (m_sourceChanges.TryDequeue(out _))
        {
        }
    }

    internal void EnsureEditable(GameScene scene)
    {
        if (!CanEdit(scene))
        {
            throw new InvalidOperationException(
                "The scene is not editable in the current presentation or belongs to a read-only source."
            );
        }
    }

    private void Detach()
    {
        m_isAttached = false;
        m_retired = true;
        m_assets.changed -= OnAssetDatabaseChanged;
        m_reloadRegistration?.Dispose();
        m_reloadRegistration = null;
        m_reloadIntegration?.Dispose();
        m_reloadIntegration = null;
        m_statePublisher.authoring = null;
        m_statePublisher.ClearAll();
        Clear();
    }

    private void EnsureAvailable() => ObjectDisposedException.ThrowIf(m_retired, this);

    private void EnsurePresentedScene(GameScene scene)
    {
        IReadOnlyList<GameScene> presentedScenes = world.loadedScenes;
        for (int i = 0; i < presentedScenes.Count; i++)
        {
            if (ReferenceEquals(presentedScenes[i], scene))
            {
                return;
            }
        }
        throw new InvalidOperationException(
            "The scene is not owned by the Editor's active Edit or Play presentation session."
        );
    }
}
