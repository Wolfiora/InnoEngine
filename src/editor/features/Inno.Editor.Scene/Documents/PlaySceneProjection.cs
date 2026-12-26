using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

internal sealed partial class PlaySceneProjection(
    ScriptExecutionSession execution,
    TypeCatalog types,
    IEditorInteractionHost? interactions,
    Func<ulong> nextVersion
) : IDisposable
{
    private readonly SceneHierarchyIndex m_index = new();
    private readonly Dictionary<EditorObjectReference, ScriptExecutionHierarchyScene> m_objects = [];
    private readonly Dictionary<EditorObjectReference, IReadOnlyList<SceneObjectSnapshot>> m_members = [];
    private readonly List<SceneObjectSnapshot> m_changed = [];
    private readonly List<EditorObjectReference> m_removed = [];
    private ScriptExecutionIdentity? m_identity;
    private IdentityDomainID m_domain;
    private ScriptExecutionHierarchy? m_source;
    private IDisposable? m_domainLease;
    private long m_editSequence;
    private IReadOnlyList<SceneObjectSnapshot> m_scenes = [];

    /// <inheritdoc/>
    public void Dispose()
    {
        m_domainLease?.Dispose();
        m_historyInspections.Clear();
        ResetInspection();
    }

    internal SceneHierarchyChange? change { get; private set; }

    internal ScriptExecutionSession session => execution;

    internal ulong version { get; private set; }

    internal IdentityDomainID domain
    {
        get
        {
            Refresh();
            return m_domain;
        }
    }

    internal IReadOnlyList<SceneObjectSnapshot> scenes
    {
        get
        {
            Refresh();
            return m_scenes;
        }
    }

    internal long NextEditSequence() => checked(++m_editSequence);

    internal IReadOnlyList<SceneObjectSnapshot> GetObjects(
        EditorObjectReference scene,
        int offset,
        int count
    ) {
        Refresh();
        if (!m_objects.TryGetValue(scene, out var source))
        {
            throw new ArgumentException("The scene has retired.", nameof(scene));
        }
        int length = Math.Min(count, Math.Max(0, source.objects.Length - offset));
        var page = new SceneObjectSnapshot[length];
        for (int index = 0; index < length; index++)
        {
            page[index] = m_index.Find(Reference(source.objects[index + offset].target))!;
        }
        return Array.AsReadOnly(page);
    }

    internal IReadOnlyList<SceneObjectSnapshot>? GetMembers(
        EditorObjectReference owner,
        SceneObjectKind ownerKind
    ) {
        Refresh();
        if (m_index.Find(owner)?.kind != ownerKind)
        {
            return null;
        }
        IReadOnlyList<SceneObjectSnapshot> members = m_members[owner];
        if (members.Count > 0 && !ReferenceEquals(members[0], m_index.Find(members[0].reference)))
        {
            m_members[owner] = members = Array.AsReadOnly(members.Select(item => m_index.Find(item.reference)!).ToArray());
        }
        return members;
    }

    internal SceneObjectSnapshot? Find(EditorObjectReference reference)
    {
        Refresh();
        return m_index.Find(reference);
    }

    internal SceneObjectSnapshot? Find(ScriptExecutionSceneTarget target)
    {
        Refresh();
        return m_domain.isValid ? m_index.Find(Reference(target)) : null;
    }

    internal SceneObjectSnapshot? FindPersistent(Guid persistentID)
    {
        Refresh();
        return m_index.Find(persistentID);
    }

    internal EditorObjectReference? FindInitialSelection(Guid persistentID) => FindPersistent(persistentID)?.reference;

    internal void Refresh()
    {
        ScriptExecutionIdentity? identity = execution.active;
        if (m_identity != identity)
        {
            m_domainLease?.Dispose();
            m_identity = identity;
            m_domain = identity.HasValue ? IdentityDomainManager.instance.Allocate() : default;
            m_editSequence = 0;
            m_domainLease = m_domain.isValid ? interactions?.RegisterProjectedDomain(m_domain, Contains) : null;
            m_source = null;
            ResetIndex();
            change = null;
            ResetInspection();
            version = nextVersion();
        }
        ScriptExecutionHierarchy? source = execution.hierarchy;
        if (ReferenceEquals(m_source, source))
        {
            return;
        }

        m_changed.Clear();
        m_removed.Clear();
        bool incremental = source is not null && m_source is not null && source.identity == m_source.identity
                           && source.scenes.Length == m_source.scenes.Length;
        for (int i = 0; incremental && i < source!.scenes.Length; i++)
        {
            ScriptExecutionHierarchyScene scene = source.scenes[i];
            incremental = scene.scene.scene == m_source!.scenes[i].scene.scene
                          && source.TryGetChanges(m_source.sequence, scene.scene.scene, out _, out _);
        }
        if (!incremental)
        {
            ResetIndex();
        }
        else
        {
            foreach (var scene in source!.scenes)
            {
                source.TryGetChanges(m_source!.sequence, scene.scene.scene, out var updates, out bool reordered);
                EditorObjectReference root = Reference(scene.scene.scene);
                if (reordered)
                {
                    HashSet<ScriptExecutionSceneTarget> current = scene.objects.Select(item => item.target).ToHashSet();
                    foreach (var previous in m_objects[root].objects)
                    {
                        if (!current.Contains(previous.target))
                        {
                            EditorObjectReference reference = Reference(previous.target);
                            RemoveMembers(reference);
                            m_index.Remove(reference);
                            m_removed.Add(reference);
                        }
                    }
                }
                foreach (var item in updates)
                {
                    RemoveMembers(Reference(item.target));
                }
                RemoveMembers(root);
            }
        }
        m_scenes = source is null ? [] : Array.AsReadOnly(source.scenes.Select(scene => CaptureScene(scene, incremental)).ToArray());
        ulong baseline = version;
        version = nextVersion();
        change = incremental
                 ? new SceneHierarchyChange(baseline, version, m_changed.ToArray(), m_removed.ToArray())
                 : null;
        m_source = source;
        RemoveRetiredInspections();
    }

    private void ResetIndex()
    {
        m_index.Clear();
        m_objects.Clear();
        m_members.Clear();
        m_scenes = [];
    }

    private void RemoveMembers(EditorObjectReference owner)
    {
        if (m_members.Remove(owner, out var members))
        {
            foreach (var item in members)
            {
                m_index.Remove(item.reference);
            }
        }
    }

    private SceneObjectSnapshot CaptureScene(
        ScriptExecutionHierarchyScene source,
        bool incremental
    ) {
        EditorObjectReference scene = Reference(source.scene.scene);
        var snapshot = new SceneObjectSnapshot(
            scene,
            scene,
            null,
            SceneObjectKind.Scene,
            types.GetTypeRef(typeof(GameScene)).stableID,
            typeof(GameScene).FullName!,
            source.name,
            true,
            false,
            false,
            null,
            null,
            null,
            null,
            source.scene.revision,
            source.elementRevision
        );
        m_index.Store(snapshot);
        m_changed.Add(snapshot);
        CaptureMembers(source.systems, scene, scene, SceneObjectKind.System, source.scene.revision, source.elementRevision);
        Guid objectType = types.GetTypeRef(typeof(GameObject)).stableID;
        ImmutableArray<ScriptExecutionHierarchyObject> records = source.objects;
        if (incremental)
        {
            execution.hierarchy!.TryGetChanges(m_source!.sequence, source.scene.scene, out records, out _);
        }
        foreach (var item in records)
        {
            EditorObjectReference target = Reference(item.target);
            var member = new SceneObjectSnapshot(
                target,
                scene,
                item.parent is { } parent ? Reference(parent) : scene,
                SceneObjectKind.Object,
                objectType,
                typeof(GameObject).FullName!,
                item.name,
                true,
                false,
                false,
                item.isEnabled,
                item.tag,
                item.layerIndex,
                item.index,
                source.scene.revision,
                source.elementRevision
            );
            m_changed.Add(member);
            m_index.Store(member);
            CaptureMembers(item.components, target, scene, SceneObjectKind.Component, source.scene.revision, source.elementRevision);
        }
        m_objects[scene] = source;
        return snapshot;
    }

    private void CaptureMembers(
        ImmutableArray<ScriptExecutionHierarchyMember> source,
        EditorObjectReference owner,
        EditorObjectReference scene,
        SceneObjectKind kind,
        ulong hierarchyRevision,
        ulong elementRevision
    ) {
        var members = new SceneObjectSnapshot[source.Length];
        for (int index = 0; index < members.Length; index++)
        {
            ScriptExecutionHierarchyMember member = source[index];
            EditorObjectReference target = Reference(member.target);
            var snapshot = new SceneObjectSnapshot(
                target,
                scene,
                owner,
                kind,
                member.typeID,
                member.typeName,
                member.typeName,
                false,
                false,
                member.isMissing,
                member.isEnabled,
                null,
                null,
                index,
                hierarchyRevision,
                elementRevision
            );
            members[index] = snapshot;
            m_index.Store(snapshot);
        }
        m_members.Add(owner, Array.AsReadOnly(members));
    }

    private EditorObjectReference Reference(ScriptExecutionSceneTarget target)
        => new(new RuntimeIdentity(m_domain, target.runtimeID), target.persistentID);

    private bool Contains(EditorObjectReference target) => m_identity == execution.active && m_index.Contains(target);
}
