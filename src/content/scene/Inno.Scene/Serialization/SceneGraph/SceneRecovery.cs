using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Scene.Components;

namespace Inno.Scene;

/// <summary>
/// Identifies a Play capture whose attachment order and property layout may be reused.
/// Retains only identity and revision values, never scene objects or generation metadata.
/// </summary>
public sealed class SceneRecovery
{
    private readonly RuntimeIdentity m_scene;
    private readonly Guid m_id;
    private readonly ulong m_hierarchy;
    private readonly ulong m_elements;
    private readonly Entry[] m_entries;
    private readonly Guid[] m_systems;
    private readonly object m_identities;

    private SceneRecovery(
        GameScene scene,
        RuntimeIdentity identity,
        SceneStructureSnapshot structure
    ) {
        m_scene = identity;
        m_id = scene.identity.persistentID;
        m_hierarchy = scene.hierarchyRevision;
        m_elements = scene.elementRevision;
        m_identities = structure.identityStamp;
        m_entries = new Entry[structure.objects.Count];
        for (int index = 0; index < m_entries.Length; index++)
        {
            GameObject owner = structure.objects[index].gameObject;
            m_entries[index] = new Entry(
                owner.captureRevision,
                owner.transform.captureRevision,
                owner.prefabInstance?.sourceAssetID,
                owner.prefabInstance?.sourceAsset.contentVersion
            );
        }
        m_systems = scene.GetSystems().Select(system => system.identity.persistentID).ToArray();
    }

    /// <summary>
    /// Freezes eligible values for the corresponding snapshot. A declined projection requires ordinary capture.
    /// </summary>
    /// <param name="scene">
    /// Current source scene on its owner thread.
    /// </param>
    /// <param name="serialization">
    /// Registry of the current deployment.
    /// </param>
    /// <param name="snapshot">
    /// The matching complete snapshot.
    /// </param>
    /// <param name="sameDeployment">
    /// Allows retaining prefab connections without reauthoring overrides.
    /// </param>
    /// <returns>
    /// A detached projection, or null before any script getter runs if the layout cannot be reused.
    /// </returns>
    public SceneRecoveryFrame? Capture(
        GameScene scene,
        SerializationRegistry serialization,
        SerializationSnapshot snapshot,
        bool sameDeployment
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(serialization);
        SceneStructureSnapshot structure = scene.CaptureStructure();
        IReadOnlyList<GameSystem> systems = scene.GetSystems();
        if (!Matches(scene, structure) || systems.Count != m_systems.Length) return null;

        // Establish eligibility before reading any user property. A decline must never evaluate a getter twice.
        var plans = new Dictionary<Type, SerializationMemberMetadata[]>();
        for (int index = 0; index < systems.Count; index++)
        {
            GameSystem system = systems[index];
            if (system.identity.persistentID != m_systems[index] || system is MissingGameSystem || !Admit(system))
            {
                return null;
            }
        }
        if (m_entries.Length > 0 && !serialization.CanProjectProperties(snapshot, typeof(Transform))) return null;
        bool captureObjects = false;
        for (int index = 0; index < m_entries.Length; index++)
        {
            SceneObjectStructureSnapshot item = structure.objects[index];
            GameObject owner = item.gameObject;
            PrefabInstanceInfo? prefab = owner.prefabInstance;
            Entry prior = m_entries[index];
            if (prefab?.sourceAssetID != prior.source || prefab?.sourceAsset.contentVersion != prior.version
                || prefab is not null && (!sameDeployment || prefab.isMissing || prefab.sourceAsset.isMissing)
            ) {
                return null;
            }
            // The mandatory Transform and object metadata have complete revision stamps.
            // Unversioned scripts still require live reads even when the hierarchy is unchanged.
            if (item.components.Count == 1)
            {
                captureObjects = captureObjects || prior.metadata is null || prior.metadata != owner.captureRevision
                                 || prior.transform is null || prior.transform != owner.transform.captureRevision;
                continue;
            }
            captureObjects = true;
            for (int slot = 0; slot < item.components.Count; slot++)
            {
                GameBehavior component = item.components[slot];
                if (component is Transform) continue;
                if (component is MissingGameBehavior || !Admit(component)) return null;
            }
        }

        // Unsupported rows decline before the expensive identity check. The full converter
        // freezes and validates the same source map once before considering any row reuse.
        _ = structure.CaptureObjectSourceIDs();
        if (!Matches(scene, structure)) return null;

        int objectCount = captureObjects ? m_entries.Length : 0;
        var frame = new SceneRecoveryFrame(scene.name, objectCount, systems.Count);
        for (int index = 0; index < objectCount; index++)
        {
            SceneObjectStructureSnapshot item = structure.objects[index];
            Entry prior = m_entries[index];
            frame.CaptureObject(index, item, prior.metadata, prior.transform, plans);
        }
        for (int index = 0; index < systems.Count; index++)
        {
            frame.CaptureSystem(index, systems[index], plans[systems[index].GetType()]);
        }
        if (plans.Count > 0)
        {
            _ = structure.CaptureObjectSourceIDs();
        }
        if (plans.Count > 0 && !Matches(scene, structure))
        {
            throw new InvalidOperationException("Scene layout changed while capturing properties.");
        }
        return frame;

        bool Admit(ISerializable owner)
        {
            Type type = owner.GetType();
            if (plans.ContainsKey(type)) return true;
            if (!serialization.CanProjectProperties(snapshot, type)) return false;
            SerializationMemberMetadata[] members = serialization.GetMetadata(type).members
                .Where(member => (member.visibility & PropertyVisibility.Serialize) != 0)
                .ToArray();
            if (members.Any(member => !member.type.IsPrimitive && member.type != typeof(decimal) && member.type != typeof(Guid)))
            {
                return false;
            }
            plans.Add(type, members);
            return true;
        }
    }

    /// <summary>
    /// Uses the frozen instance state instead of replaying asset overrides during same-deployment recovery.
    /// </summary>
    /// <param name="context">
    /// The session's normal asset and reference context.
    /// </param>
    /// <returns>
    /// A context limited to exact instance restoration.
    /// </returns>
    public static SerializationContext PreserveInstanceState(SerializationContext context)
        => context.With(new ExactRestore());

    /// <summary>
    /// Captures the layout of a complete scene snapshot on the owner thread.
    /// </summary>
    /// <param name="scene">
    /// Source of the completed capture.
    /// </param>
    /// <returns>
    /// A layout stamp or null when the source cannot certify reuse.
    /// </returns>
    public static SceneRecovery? Bind(GameScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        SceneStructureSnapshot structure = scene.CaptureStructure();
        return scene.identity.runtimeIdentity is { } identity
               ? new SceneRecovery(scene, identity, structure)
               : null;
    }

    internal Func<int, SceneObjectStructureSnapshot, SerializationSnapshot?>? ReuseRows(
        GameScene scene,
        SceneStructureSnapshot structure,
        SerializationSnapshot baseline
    ) {
        if (!Matches(scene, structure))
        {
            return null;
        }

        // Mixed scenes can contain properties requiring a full converter. Such rows must not
        // prevent reuse of other rows whose entire state has a complete version stamp.
        return (
            index,
            item
        ) =>
        {
            if (item.components.Count != 1 || scene.hierarchyRevision != m_hierarchy || scene.elementRevision != m_elements)
            {
                return null;
            }
            ref readonly Entry prior = ref m_entries[index];
            GameObject owner = item.gameObject;
            Transform transform = owner.transform;
            return prior.source is null && owner.prefabInstance is null
                   && prior.metadata is not null && prior.metadata == owner.captureRevision
                   && prior.transform is not null && prior.transform == transform.captureRevision
                   ? baseline
                   : null;
        };
    }

    private bool Matches(
        GameScene scene,
        SceneStructureSnapshot structure
    ) => scene.identity.runtimeIdentity == m_scene && scene.identity.persistentID == m_id
         && scene.elementRevision == m_elements && scene.hierarchyRevision == m_hierarchy
         && structure.objects.Count == m_entries.Length && structure.identityStamp == m_identities;

    internal sealed class ExactRestore;

    private readonly record struct Entry(
        ulong? metadata,
        ulong? transform,
        Guid? source,
        long? version
    );
}
