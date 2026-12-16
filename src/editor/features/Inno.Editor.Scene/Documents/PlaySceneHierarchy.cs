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

internal sealed partial class PlaySceneHierarchy(
    ScriptExecutionSession execution,
    TypeCatalog types,
    IEditorInteractionHost? interactions
) : IDisposable
{
    private ScriptExecutionIdentity? m_identity;
    private IdentityDomainID m_domain;
    private ScriptExecutionHierarchy? m_source;
    private IDisposable? m_domainLease;
    private long m_editSequence;
    private IReadOnlyList<SceneObjectSnapshot> m_scenes = [];
    private Dictionary<Guid, SceneObjectSnapshot> m_persistentTargets = [];
    private Dictionary<EditorObjectReference, SceneObjectSnapshot> m_targets = [];
    private Dictionary<EditorObjectReference, IReadOnlyList<SceneObjectSnapshot>> m_objects = [];
    private Dictionary<EditorObjectReference, IReadOnlyList<SceneObjectSnapshot>> m_members = [];

    /// <inheritdoc/>
    public void Dispose()
    {
        m_domainLease?.Dispose();
        m_historyInspections.Clear();
        ResetInspection();
    }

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

    internal IReadOnlyList<SceneObjectSnapshot>? GetObjects(EditorObjectReference scene)
    {
        Refresh();
        return m_objects.GetValueOrDefault(scene);
    }

    internal IReadOnlyList<SceneObjectSnapshot>? GetMembers(
        EditorObjectReference owner,
        SceneObjectKind ownerKind
    ) {
        Refresh();
        return m_targets.GetValueOrDefault(owner)?.kind == ownerKind ? m_members[owner] : null;
    }

    internal SceneObjectSnapshot? Find(EditorObjectReference reference)
    {
        Refresh();
        return m_targets.GetValueOrDefault(reference);
    }

    internal SceneObjectSnapshot? Find(ScriptExecutionSceneTarget target)
    {
        Refresh();
        return m_domain.isValid ? m_targets.GetValueOrDefault(Reference(target)) : null;
    }

    internal SceneObjectSnapshot? FindPersistent(Guid persistentID)
    {
        Refresh();
        return m_persistentTargets.GetValueOrDefault(persistentID);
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
            m_targets = [];
            m_persistentTargets = [];
            m_objects = [];
            m_members = [];
            m_scenes = [];
            ResetInspection();
            version++;
        }
        ScriptExecutionHierarchy? source = execution.hierarchy;
        if (ReferenceEquals(m_source, source))
        {
            return;
        }

        m_source = source;
        m_targets = [];
        m_persistentTargets = [];
        m_objects = [];
        m_members = [];
        m_scenes = source is null ? [] : Array.AsReadOnly(source.scenes.Select(CaptureScene).ToArray());
        foreach (SceneObjectSnapshot snapshot in m_targets.Values)
        {
            m_persistentTargets.Add(snapshot.reference.persistentID, snapshot);
        }
        RemoveRetiredInspections();
        version++;
    }

    private SceneObjectSnapshot CaptureScene(ScriptExecutionHierarchyScene source)
    {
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
        m_targets.Add(scene, snapshot);
        CaptureMembers(source.systems, scene, scene, SceneObjectKind.System, source.scene.revision, source.elementRevision);
        Guid objectType = types.GetTypeRef(typeof(GameObject)).stableID;
        var objects = new SceneObjectSnapshot[source.objects.Length];
        for (int index = 0; index < objects.Length; index++)
        {
            ScriptExecutionHierarchyObject item = source.objects[index];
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
            objects[index] = member;
            m_targets.Add(target, member);
            CaptureMembers(item.components, target, scene, SceneObjectKind.Component, source.scene.revision, source.elementRevision);
        }
        m_objects.Add(scene, Array.AsReadOnly(objects));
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
            m_targets.Add(target, snapshot);
        }
        m_members.Add(owner, Array.AsReadOnly(members));
    }

    private EditorObjectReference Reference(ScriptExecutionSceneTarget target)
        => new(new RuntimeIdentity(m_domain, target.runtimeID), target.persistentID);

    private bool Contains(EditorObjectReference target)
        => m_identity == execution.active && m_targets.ContainsKey(target);
}
