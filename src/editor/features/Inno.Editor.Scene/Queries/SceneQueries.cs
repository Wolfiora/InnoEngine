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
[EditorModule("scene-queries", order: 211)]
public sealed partial class SceneQueries : EditorModule, IEditorRuntimeWorlds
{
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly InspectionMetadata m_inspectionMetadata = new();
    private readonly Dictionary<RuntimeSession, WorldRegistration> m_worlds = [];
    private readonly EditorSceneWorkspace m_workspace;
    private readonly IEditorInteractionHost m_interactions;
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private bool m_active;

    internal SceneQueries(
        EditorSceneWorkspace workspace,
        IEditorInteractionHost interactions
    ) {
        m_workspace = workspace;
        m_interactions = interactions;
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
        return Page(m_workspace.scenes, offset, count);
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
            SceneObjectKind.Component => m_workspace.types.GetSubTypesOf<GameComponent>(),
            SceneObjectKind.System => m_workspace.types.GetSubTypesOf<GameSystem>(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), "Only component and system declarations are extensible.")
        };
        AuthoringElementKind role = kind == SceneObjectKind.Component ? AuthoringElementKind.Component : AuthoringElementKind.System;
        IEnumerable<SceneTypeSnapshot> remote = (authoring?.manifest?.types ?? [])
            .Where(item => item.kind == role)
            .Select(item => new SceneTypeSnapshot(item.id, item.name, kind));
        return Array.AsReadOnly(
            declared.Select(reference => (reference, type: reference.Resolve(m_workspace.types)))
                .Where(static item => (
                    !item.type.IsAbstract && !item.type.ContainsGenericParameters
                    && item.type != typeof(MissingGameComponent) && item.type != typeof(MissingGameSystem)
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
        using IDisposable operation = EnterQuery(0, 1);
        return PresentedScenes().Any(
            scene => (
                scene.identity.runtimeIdentity == snapshot.scene.runtimeIdentity
                && scene.identity.persistentID == snapshot.scene.persistentID
                && scene.hierarchyRevision == snapshot.hierarchyRevision
            )
        );
    }

    /// <inheritdoc/>
    [ScriptingApiIgnore]
    public IDisposable Register(
        RuntimeSession session,
        Action? refresh = null
    ) {
        ArgumentNullException.ThrowIfNull(session);
        EnsureActive();
        using IDisposable scope = session.EnterExecutionScope();
        var registration = new WorldRegistration(this, session, refresh);
        if (!m_worlds.TryAdd(session, registration))
        {
            throw new InvalidOperationException("The runtime world is already registered.");
        }
        return registration;
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => m_active = true;

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_active = false;
        foreach (WorldRegistration registration in m_worlds.Values)
        {
            registration.Revoke();
        }
        m_worlds.Clear();
        CancelAuthoringCommand();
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

    private T Resolve<T>(EditorObjectReference reference)
        where T : EngineObject
    {
        foreach ((RuntimeSession session, WorldRegistration registration) in m_worlds)
        {
            if (session.identities.domainID == reference.runtimeIdentity.domainID)
            {
                registration.Refresh();
                break;
            }
        }
        if (!m_interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? identity)
            || identity is not T target || target.isDestroyed || target.identity.persistentID != reference.persistentID
            || !IsCommitted(reference, target)
        ) {
            throw new ArgumentException("The exact target is not present in this Editor scene world.", nameof(reference));
        }
        return target;
    }

    private bool IsCommitted(
        EditorObjectReference reference,
        EngineObject target
    ) => ReferenceEquals(m_workspace.world.FindCommitted<EngineObject>(reference.runtimeIdentity), target)
         || m_worlds.Keys.Any(
             session => ReferenceEquals(session.scenes.FindCommitted<EngineObject>(reference.runtimeIdentity), target)
         );

    private IReadOnlyList<SceneObjectSnapshot> Page(
        IEnumerable<EngineObject> objects,
        int offset,
        int count
    ) => Array.AsReadOnly(objects.Skip(offset).Take(count).Select(Capture).ToArray());

    private SceneObjectSnapshot Capture(EngineObject target)
    {
        GameScene scene = OwnerScene(target);
        EngineObject? parent = target switch
        {
            GameScene => null,
            GameObject value => (EngineObject?)value.transform.parent?.gameObject ?? scene,
            GameComponent component => component.gameObject,
            _ => scene
        };
        SceneObjectKind kind = target switch
        {
            GameScene => SceneObjectKind.Scene,
            GameObject => SceneObjectKind.Object,
            GameComponent => SceneObjectKind.Component,
            _ => SceneObjectKind.System
        };
        TypeRef type = target switch
        {
            MissingGameComponent component => component.missingType,
            MissingGameSystem system => system.missingType,
            _ => m_workspace.types.GetTypeRef(target.GetType())
        };
        string typeName = target switch
        {
            MissingGameComponent component => component.missingTypeName,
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
            target is GameScene && m_workspace.scenes.Contains(scene) && m_workspace.IsDirty(scene),
            target is MissingGameComponent or MissingGameSystem && FindDeclaration(type, kind) is null,
            target switch
            {
                GameObject value => value.activeSelf,
                GameBehavior value => value.enabled,
                GameSystem value => value.enabled,
                _ => null
            },
            (target as GameObject)?.tag,
            (target as GameObject)?.layer.index,
            (target as GameObject)?.transform.siblingIndex,
            scene.hierarchyRevision
        );
    }

    private IEnumerable<GameScene> PresentedScenes()
        => m_workspace.scenes.Concat(m_worlds.Keys.SelectMany(static world => world.scenes.loadedScenes));

    private IDisposable? EnterWorld(GameScene scene)
        => m_worlds.Keys.FirstOrDefault(world => world.scenes.loadedScenes.Contains(scene))?.EnterExecutionScope();

    private GameScene OwnerScene(EngineObject target)
        => target switch
    {
        GameScene scene => scene,
        GameObject value => value.scene,
        GameComponent component => component.gameObject.scene,
        GameSystem system => PresentedScenes().FirstOrDefault(scene => scene.GetSystems().Contains(system))
                             ?? throw new ArgumentException("The system has no presented scene.", nameof(target)),
        _ => throw new ArgumentException("The target is not a scene member.", nameof(target))
    };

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
