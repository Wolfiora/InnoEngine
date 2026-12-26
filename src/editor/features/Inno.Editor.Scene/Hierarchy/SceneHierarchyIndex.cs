using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

internal sealed class SceneHierarchyIndex
{
    private readonly Dictionary<Guid, EditorObjectReference> m_persistent = [];
    private readonly Dictionary<EditorObjectReference, SceneObjectSnapshot> m_targets = [];

    internal void Clear()
    {
        m_targets.Clear();
        m_persistent.Clear();
    }

    internal void Store(SceneObjectSnapshot item)
    {
        m_targets[item.reference] = item;
        m_persistent[item.reference.persistentID] = item.reference;
    }

    internal void Remove(EditorObjectReference reference)
    {
        m_targets.Remove(reference);
        m_persistent.Remove(reference.persistentID);
    }

    internal bool Contains(EditorObjectReference target) => m_targets.ContainsKey(target);

    internal bool TryFind(
        EditorObjectReference target,
        [NotNullWhen(true)] out SceneObjectSnapshot? result
    ) {
        result = Find(target);
        return result is not null;
    }

    internal SceneObjectSnapshot? Find(Guid id) => m_persistent.TryGetValue(id, out var address) ? Find(address) : null;

    internal SceneObjectSnapshot? Find(EditorObjectReference target)
    {
        if (!m_targets.TryGetValue(target, out var item))
        {
            return null;
        }
        // Revision stamps belong to the scene. Refresh detached rows only when requested.
        SceneObjectSnapshot current = item.WithRevision(m_targets[item.scene]);
        if (!ReferenceEquals(item, current))
        {
            m_targets[target] = current;
        }
        return current;
    }
}
