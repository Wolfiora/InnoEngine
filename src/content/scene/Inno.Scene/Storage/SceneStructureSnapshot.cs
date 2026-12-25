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

    internal SceneStructureSnapshot(IReadOnlyList<SceneObjectStructureSnapshot> objects)
    {
        this.objects = objects;
    }

    internal IReadOnlyList<SceneObjectStructureSnapshot> objects { get; }

    // Recovery retains the token alone. Replacing either the layout or a source identity
    // invalidates the token without retaining objects from an unloaded generation.
    internal object identityStamp { get; private set; } = new();

    internal bool hasMissingBehaviors { get; private set; }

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
                hasMissingBehaviors |= component is MissingGameBehavior;
                sourceIDs.Add(component, component.identity.persistentID);
            }
        }
        // Replace the projection so an already borrowed graph write keeps its original identities.
        var frozen = new ReadOnlyDictionary<EngineObject, Guid>(sourceIDs);
        if (m_sourceIDs is not null)
        {
            identityStamp = new object();
        }
        m_sourceIDs = sourceIDs;
        m_frozenSourceIDs = frozen;
        return frozen;
    }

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
