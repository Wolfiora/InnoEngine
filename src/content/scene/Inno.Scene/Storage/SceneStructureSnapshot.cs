using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Inno.Scene;

/// <summary>
/// Owns one attachment snapshot and its frozen object/component serialization identities.
/// </summary>
internal sealed class SceneStructureSnapshot
{
    private Dictionary<EngineObject, Guid>? m_sourceIDs;
    private IReadOnlyDictionary<EngineObject, Guid>? m_frozenSourceIDs;
    private (ulong metadata, ulong transform)[]? m_revisions;
    private ulong? m_captureRevision = 0;

    internal SceneStructureSnapshot(IReadOnlyList<SceneObjectStructureSnapshot> objects)
    {
        this.objects = objects;
    }

    internal IReadOnlyList<SceneObjectStructureSnapshot> objects { get; }

    // Compare exact owner revisions in attachment order. A single changed object must not rebuild
    // a scene-sized Core key. Script properties and hierarchy order have separate guards.
    internal ulong? CaptureBuiltInRevision()
    {
        _ = CaptureObjectSourceIDs();
        m_revisions ??= new (ulong, ulong)[objects.Count];
        for (int index = 0; index < objects.Count; index++)
        {
            GameObject owner = objects[index].gameObject;
            if (owner.prefabInstance is not null || owner.captureRevision is not { } metadata
                || owner.transform.captureRevision is not { } transform
            ) {
                return null;
            }
            if (m_revisions[index] != (metadata, transform))
            {
                m_revisions[index] = (metadata, transform);
                AdvanceCaptureRevision();
            }
        }
        return m_captureRevision;
    }

    internal IReadOnlyDictionary<EngineObject, Guid> CaptureObjectSourceIDs()
    {
        if (m_sourceIDs is not null && HasCurrentIdentities(m_sourceIDs))
        {
            return m_frozenSourceIDs!;
        }

        int count = objects.Count;
        foreach (SceneObjectStructureSnapshot entry in objects)
        {
            count = checked(count + entry.components.Count);
        }
        var sourceIDs = new Dictionary<EngineObject, Guid>(count, ReferenceEqualityComparer.Instance);
        foreach (SceneObjectStructureSnapshot entry in objects)
        {
            sourceIDs.Add(entry.gameObject, entry.gameObject.identity.persistentID);
            for (int index = 0; index < entry.components.Count; index++)
            {
                GameBehavior component = entry.components[index];
                sourceIDs.Add(component, component.identity.persistentID);
            }
        }
        // Replace the projection so an already borrowed graph write keeps its original identities.
        var frozen = new ReadOnlyDictionary<EngineObject, Guid>(sourceIDs);
        AdvanceCaptureRevision();
        m_sourceIDs = sourceIDs;
        m_frozenSourceIDs = frozen;
        return frozen;
    }

    private void AdvanceCaptureRevision()
        => m_captureRevision = m_captureRevision is { } current && current < ulong.MaxValue ? current + 1 : null;

    private static bool HasCurrentIdentities(Dictionary<EngineObject, Guid> sourceIDs)
    {
        // Core registry rebinding can replace an identity without changing the structural snapshot.
        foreach ((EngineObject value, Guid persistentID) in sourceIDs)
        {
            if (value.identity.persistentID != persistentID)
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Captures the stable attachment order for one scene object.
/// </summary>
/// <param name="gameObject">
/// The game object used to initialize this instance.
/// </param>
/// <param name="components">
/// The components used to initialize this instance.
/// </param>
internal sealed record SceneObjectStructureSnapshot(
    GameObject gameObject,
    IReadOnlyList<GameBehavior> components
);
