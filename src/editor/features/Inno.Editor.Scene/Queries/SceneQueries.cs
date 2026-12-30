using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;
using Inno.Editor.Core;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

/// <summary>
/// Reads the presented scene world through explicit identities and independently owned snapshots.
/// </summary>
/// <remarks>
/// Use on the Editor owner thread while this module is active. Queries pin the current type generation,
/// never open documents or record History, and reject retired or foreign identities without rebinding by name.
/// Results remain readable after edits or shutdown. Refresh between pages if the scene changes.
/// </remarks>
[EditorModule("scene-queries", order = 211)]
public sealed partial class SceneQueries : EditorModule, IEditorPreviewWorlds
{
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly InspectionMetadata m_inspectionMetadata = new();
    private readonly Dictionary<RuntimeSession, WorldRegistration> m_worlds = [];
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private EditorSceneWorkspace m_workspace = default!;
    private IEditorInteractionHost m_interactions = default!;
    private bool m_active;

    /// <summary>
    /// Gets the current Play hierarchy revision for presentation invalidation, or null in Edit.
    /// </summary>
    [ScriptingApiIgnore]
    public ulong? playHierarchyVersion
    {
        get
        {
            EnsureActive();
            PlaySceneProjection? hierarchy = m_workspace.playHierarchy;
            hierarchy?.Refresh();
            return hierarchy?.version;
        }
    }

    /// <summary>
    /// Reads one contiguous hierarchy change. Rebuild from the current snapshot if the baseline expired.
    /// </summary>
    /// <param name="version">
    /// Previous publication in this workspace.
    /// </param>
    /// <returns>
    /// The next change, or null for a reset or absent Play projection.
    /// </returns>
    [ScriptingApiIgnore]
    public SceneHierarchyChange? ReadHierarchyChanges(ulong version)
    {
        EnsureActive();
        PlaySceneProjection? projection = m_workspace.playHierarchy;
        projection?.Refresh();
        return projection?.change is { } change && change.previous == version ? change : null;
    }

    /// <summary>
    /// Checks whether a reference addresses the current Play projection, even before its snapshot arrives.
    /// </summary>
    /// <param name="reference">
    /// An exact reference, such as one returned by a completed Play edit.
    /// </param>
    /// <returns>
    /// Whether the reference belongs to the current Play generation, not whether its target exists.
    /// </returns>
    [ScriptingApiIgnore]
    public bool IsCurrentPlayReference(EditorObjectReference reference)
    {
        EnsureActive();
        return reference.runtimeIdentity.domainID.isValid && PlayProjectionFor(reference) is not null;
    }

    /// <summary>
    /// Finds the snapshot for an exact scene, object, component or system reference.
    /// </summary>
    /// <param name="reference">
    /// The reference from a previous scene query.
    /// </param>
    /// <returns>
    /// The current snapshot, or null when the target is no longer presented.
    /// </returns>
    public SceneObjectSnapshot? FindHierarchyTarget(EditorObjectReference reference)
    {
        using IDisposable operation = EnterQuery(0, 1);
        if (PlayProjectionFor(reference) is { } hierarchy)
        {
            return hierarchy.Find(reference);
        }
        return FindLocalTarget<EngineObject>(reference) is { } target
               ? Capture(target)
               : null;
    }

    /// <summary>
    /// Captures loaded scenes in their presented order.
    /// </summary>
    /// <param name="offset">
    /// Non-negative number of entries to skip.
    /// </param>
    /// <param name="count">
    /// Maximum page size, from one through one thousand.
    /// </param>
    /// <returns>
    /// An owned page of scene identities and names.
    /// </returns>
    public IReadOnlyList<SceneObjectSnapshot> GetScenes(
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        return m_workspace.playHierarchy is { } hierarchy
               ? PageSnapshots(hierarchy.scenes, offset, count)
               : Page(m_workspace.scenes, offset, count);
    }

    /// <summary>
    /// Reads the source scenes independently of the presented Play world.
    /// </summary>
    /// <param name="offset">
    /// Non-negative number of scenes to skip.
    /// </param>
    /// <param name="count">
    /// Maximum page size, from one through one thousand.
    /// </param>
    /// <returns>
    /// Detached authoring snapshots in source workspace order.
    /// </returns>
    public IReadOnlyList<SceneObjectSnapshot> GetAuthoringScenes(
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        return Page(m_workspace.authoringSession.scenes.loadedScenes, offset, count);
    }

    /// <summary>
    /// Captures all committed objects in one scene's storage order, including nested objects.
    /// </summary>
    /// <param name="scene">
    /// Exact reference to a currently presented scene.
    /// </param>
    /// <param name="offset">
    /// Non-negative number of objects to skip.
    /// </param>
    /// <param name="count">
    /// Maximum page size, from one through one thousand.
    /// </param>
    /// <returns>
    /// An owned page whose parent references describe hierarchy without recursive expansion.
    /// </returns>
    public IReadOnlyList<SceneObjectSnapshot> GetObjects(
        EditorObjectReference scene,
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        if (PlayProjectionFor(scene) is { } hierarchy)
        {
            return hierarchy.GetObjects(scene, offset, count);
        }
        return Page(Resolve<GameScene>(scene).GetObjects(), offset, count);
    }

    /// <summary>
    /// Captures an object's components in their declared order, including missing placeholders.
    /// </summary>
    /// <param name="owner">
    /// Exact reference to an object in the presented world.
    /// </param>
    /// <param name="offset">
    /// Non-negative number of components to skip.
    /// </param>
    /// <param name="count">
    /// Maximum page size, from one through one thousand.
    /// </param>
    /// <returns>
    /// Owned component descriptions with their original stable type identities.
    /// </returns>
    public IReadOnlyList<SceneObjectSnapshot> GetComponents(
        EditorObjectReference owner,
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        if (PlayProjectionFor(owner) is { } hierarchy)
        {
            return PageSnapshots(
                hierarchy.GetMembers(owner, SceneObjectKind.Object)
                ?? throw new ArgumentException("The exact owner is not in the Play projection.", nameof(owner)),
                offset,
                count
            );
        }
        return Page(Resolve<GameObject>(owner).GetComponents(), offset, count);
    }

    /// <summary>
    /// Captures a scene's systems in their declared order, including missing placeholders.
    /// </summary>
    /// <param name="scene">
    /// Exact reference to a currently presented scene.
    /// </param>
    /// <param name="offset">
    /// Non-negative number of systems to skip.
    /// </param>
    /// <param name="count">
    /// Maximum page size, from one through one thousand.
    /// </param>
    /// <returns>
    /// Owned system descriptions.
    /// </returns>
    public IReadOnlyList<SceneObjectSnapshot> GetSystems(
        EditorObjectReference scene,
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        if (PlayProjectionFor(scene) is { } hierarchy)
        {
            return PageSnapshots(
                hierarchy.GetMembers(scene, SceneObjectKind.Scene)
                ?? throw new ArgumentException("The exact scene is not in the Play projection.", nameof(scene)),
                offset,
                count
            );
        }
        return Page(Resolve<GameScene>(scene).GetSystems(), offset, count);
    }

    /// <summary>
    /// Lists current concrete component or system declarations in stable-identity order without constructing them.
    /// </summary>
    /// <param name="kind">
    /// Component or System; other roles are rejected.
    /// </param>
    /// <param name="offset">
    /// Non-negative number of declarations to skip.
    /// </param>
    /// <param name="count">
    /// Maximum page size, from one through one thousand.
    /// </param>
    /// <returns>
    /// Neutral type identities. Availability on a particular target is determined by its action query.
    /// </returns>
    public IReadOnlyList<SceneTypeSnapshot> GetTypes(
        SceneObjectKind kind,
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        IReadOnlyList<TypeRef> declared = kind switch
        {
            SceneObjectKind.Component => m_workspace.types.GetSubTypesOf<GameBehavior>(),
            SceneObjectKind.System => m_workspace.types.GetSubTypesOf<GameSystem>(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), "Only component and system declarations are extensible.")
        };
        AuthoringElementKind role = kind == SceneObjectKind.Component ? AuthoringElementKind.Component : AuthoringElementKind.System;
        IEnumerable<SceneTypeSnapshot> remote = (authoringManifest?.types ?? [])
            .Where(item => item.kind == role)
            .Select(item => new SceneTypeSnapshot(item.id, item.name, kind));
        return Array.AsReadOnly(
            declared.Select(reference => (reference, type: reference.Resolve(m_workspace.types)))
                .Where(static item => (
                    !item.type.IsAbstract && !item.type.ContainsGenericParameters
                    && item.type != typeof(MissingGameBehavior) && item.type != typeof(MissingGameSystem)
                ))
                .Select(item => new SceneTypeSnapshot(item.reference.stableID, item.type.FullName ?? item.type.Name, kind))
                .Concat(remote)
                .OrderBy(static item => item.typeID)
                .Skip(offset)
                .Take(count)
                .ToArray()
        );
    }

    /// <summary>
    /// Checks whether a captured hierarchy placement still describes the presented scene.
    /// </summary>
    /// <param name="snapshot">
    /// The presentation snapshot whose scene registration and hierarchy revision are checked.
    /// </param>
    /// <returns>
    /// True if the exact scene is still presented at the captured revision.
    /// </returns>
    public bool IsHierarchyCurrent(SceneObjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return FindHierarchyTarget(snapshot.reference) is { } current && current.scene == snapshot.scene
               && current.hierarchyRevision == snapshot.hierarchyRevision;
    }

    /// <inheritdoc/>
    IDisposable IEditorPreviewWorlds.Register(
        RuntimeSession session,
        Action? refresh
    ) {
        ArgumentNullException.ThrowIfNull(session);
        EnsureActive();
        if (session.options.kind != RuntimeSessionKind.Preview)
        {
            throw new ArgumentException("Only a Preview session can be registered with scene queries.", nameof(session));
        }
        using IDisposable scope = session.EnterExecutionScope();
        var registration = new WorldRegistration(this, session, refresh);
        if (!m_worlds.TryAdd(session, registration))
        {
            throw new InvalidOperationException("The runtime world is already registered.");
        }
        return registration;
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        EditorSceneWorkspace workspace = context.modules.Get<EditorSceneWorkspace>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        m_workspace = workspace;
        m_interactions = interactions;
        m_active = true;
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_active = false;
        m_declarations = null;
        RetireConditions();
        foreach (WorldRegistration registration in m_worlds.Values)
        {
            registration.Revoke();
        }
        m_worlds.Clear();
    }

    internal bool HasAuthoringScenes()
    {
        using IDisposable operation = EnterQuery(0, 1);
        // Menu availability only needs membership. Capturing a scene also checks its serialized content.
        return m_workspace.authoringSession.scenes.loadedScenes.Count != 0;
    }

    internal SceneObjectSnapshot? FindActiveAuthoringScene()
        => m_workspace.canPersist && m_workspace.activeScene is { } active
           ? FindHierarchyTarget(EditorObjectReference.Capture(active))
           : null;

    internal SceneObjectSnapshot[]? FindActionTargets(IReadOnlyList<object> targets)
    {
        var snapshots = new SceneObjectSnapshot[targets.Count];
        for (int index = 0; index < targets.Count; index++)
        {
            if (targets[index] is not EditorObjectReference reference || FindHierarchyTarget(reference) is not { } snapshot)
            {
                return null;
            }
            snapshots[index] = snapshot;
        }
        return snapshots;
    }

    internal (SceneObjectSnapshot component, ulong version) GetSelectedComponent(Guid typeID)
    {
        EditorSelectionSnapshot selection = m_interactions.GetSelection();
        if (selection.references.Count != 1 || FindHierarchyTarget(selection.references[0]) is not { kind: SceneObjectKind.Object } owner)
        {
            throw new InvalidOperationException("Select exactly one current scene object.");
        }
        SceneObjectSnapshot? match = null;
        for (int offset = 0; ; offset += 100)
        {
            IReadOnlyList<SceneObjectSnapshot> page = GetComponents(owner.reference, offset, 100);
            foreach (SceneObjectSnapshot member in page)
            {
                if (member.typeID != typeID) continue;
                if (match is not null)
                {
                    throw new InvalidOperationException("Several components match the requested type.");
                }
                match = member;
            }
            if (page.Count < 100) break;
        }
        if (match is null || match.isMissing)
        {
            throw new InvalidOperationException("The requested component is absent or missing.");
        }
        return (match, selection.version);
    }

    private void EnsureActive()
    {
        if (Environment.CurrentManagedThreadId != m_ownerThread || !m_active)
        {
            throw new InvalidOperationException("Scene queries require their active Editor owner thread.");
        }
    }

    private IDisposable EnterQuery(
        int offset,
        int count
    ) {
        EnsureActive();
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 1000);
        return m_workspace.types.AcquireOperation("Editor scene query");
    }

    private T? FindLocalTarget<T>(
        EditorObjectReference reference,
        bool refresh = false
    ) where T : EngineObject
    {
        RuntimeIdentity address = reference.runtimeIdentity;
        RuntimeSession authoring = m_workspace.authoringSession;
        if (authoring.identities.domainID == address.domainID)
        {
            return FindIn(authoring.scenes);
        }
        foreach ((RuntimeSession session, WorldRegistration registration) in m_worlds)
        {
            if (session.identities.domainID == address.domainID)
            {
                if (refresh)
                {
                    registration.Refresh();
                }
                return FindIn(session.scenes);
            }
        }
        return null;

        T? FindIn(SceneWorld world)
            => world.FindCommitted<T>(address) is { } target && target.identity.persistentID == reference.persistentID
               ? target
               : null;
    }

    private T Resolve<T>(EditorObjectReference reference)
        where T : EngineObject
            => FindLocalTarget<T>(reference, refresh: true)
               ?? throw new ArgumentException("The exact target is not present in this Editor scene world.", nameof(reference));

    private IReadOnlyList<SceneObjectSnapshot> Page(
        IEnumerable<EngineObject> objects,
        int offset,
        int count
    ) => Array.AsReadOnly(objects.Skip(offset).Take(count).Select(Capture).ToArray());

    private SceneObjectSnapshot Capture(EngineObject target)
    {
        GameScene scene = OwnerScene(target);
        SceneWorld? owner = FindLocalWorld(scene);
        EngineObject? parent = target switch
        {
            GameScene => null,
            GameObject value => (EngineObject?)value.transform.parent?.gameObject ?? scene,
            GameBehavior component => component.gameObject,
            _ => scene
        };
        SceneObjectKind kind = target switch
        {
            GameScene => SceneObjectKind.Scene,
            GameObject => SceneObjectKind.Object,
            GameBehavior => SceneObjectKind.Component,
            _ => SceneObjectKind.System
        };
        TypeRef type = target switch
        {
            MissingGameBehavior component => component.missingType,
            MissingGameSystem system => system.missingType,
            _ => m_workspace.types.GetTypeRef(target.GetType())
        };
        string typeName = target switch
        {
            MissingGameBehavior component => component.missingTypeName,
            MissingGameSystem system => system.missingTypeName,
            _ => target.GetType().FullName ?? target.GetType().Name
        };
        return new SceneObjectSnapshot(
            EditorObjectReference.Capture(target),
            EditorObjectReference.Capture(scene),
            parent is null ? null : EditorObjectReference.Capture(parent),
            kind,
            type.stableID,
            typeName,
            target is GameScene document ? document.name : target is GameObject gameObject ? gameObject.name : typeName,
            m_workspace.CanEdit(scene),
            target is GameScene && ReferenceEquals(owner, m_workspace.authoringSession.scenes) && m_workspace.IsDirty(scene),
            target is MissingGameBehavior or MissingGameSystem && FindDeclaration(type, kind) is null,
            target switch
            {
                GameObject value => value.activeSelf,
                Transform or MissingGameBehavior => null,
                GameBehavior value => value.enabled,
                GameSystem value => value.enabled,
                _ => null
            },
            (target as GameObject)?.tag,
            (target as GameObject)?.layer.index,
            target switch
            {
                GameScene value => owner?.GetSceneIndex(value),
                GameObject value => value.transform.siblingIndex,
                GameBehavior value => value.gameObject.GetComponentIndex(value),
                GameSystem value => scene.GetSystemIndex(value),
                _ => null
            },
            scene.hierarchyRevision
        );
    }

    private PlaySceneProjection? PlayProjectionFor(EditorObjectReference reference)
        => m_workspace.playHierarchy is { } hierarchy && hierarchy.domain == reference.runtimeIdentity.domainID
           ? hierarchy
           : null;

    private IEnumerable<GameScene> LocalScenes()
        => m_workspace.authoringSession.scenes.loadedScenes
            .Concat(m_worlds.Keys.SelectMany(static world => world.scenes.loadedScenes));

    private SceneWorld? FindLocalWorld(GameScene scene) => FindLocalSession(scene)?.scenes;

    private RuntimeSession? FindLocalSession(GameScene scene)
        => m_workspace.authoringSession.scenes.loadedScenes.Contains(scene)
           ? m_workspace.authoringSession
           : m_worlds.Keys.FirstOrDefault(world => world.scenes.loadedScenes.Contains(scene));

    private GameScene OwnerScene(EngineObject target)
        => target switch
    {
        GameScene scene => scene,
        GameObject value => value.scene,
        GameBehavior component => component.gameObject.scene,
        GameSystem system => LocalScenes().FirstOrDefault(scene => scene.GetSystems().Contains(system))
                             ?? throw new ArgumentException("The system has no presented scene.", nameof(target)),
        _ => throw new ArgumentException("The target is not a scene member.", nameof(target))
    };

    private static IReadOnlyList<SceneObjectSnapshot> PageSnapshots(
        IReadOnlyList<SceneObjectSnapshot> snapshots,
        int offset,
        int count
    ) => Array.AsReadOnly(snapshots.Skip(offset).Take(count).ToArray());

    private sealed class WorldRegistration : IDisposable
    {
        private SceneQueries? m_owner;
        private RuntimeSession? m_session;
        private Action? m_refresh;

        internal WorldRegistration(
            SceneQueries owner,
            RuntimeSession session,
            Action? refresh
        ) {
            m_owner = owner;
            m_session = session;
            m_refresh = refresh;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (m_owner is null)
            {
                return;
            }

            m_owner.EnsureActive();
            m_owner.m_worlds.Remove(m_session!);
            Revoke();
        }

        internal void Refresh()
        {
            m_refresh?.Invoke();
            ObjectDisposedException.ThrowIf(m_owner is null, this);
        }

        internal void Revoke()
        {
            m_refresh = null;
            m_session = null;
            m_owner = null;
        }
    }
}
