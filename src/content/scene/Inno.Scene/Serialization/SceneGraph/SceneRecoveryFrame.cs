using System;
using System.Collections.Generic;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Scene.Components;

namespace Inno.Scene;

/// <summary>
/// Owns a detached frame of scalar values for an immutable scene layout. Encoding never calls game code.
/// </summary>
public sealed class SceneRecoveryFrame
{
    private readonly string m_name;
    private readonly ObjectState[] m_objects;
    private readonly Property[][] m_systems;

    internal SceneRecoveryFrame(
        string name,
        int objects,
        int systems
    ) {
        m_name = name;
        m_objects = new ObjectState[objects];
        m_systems = new Property[systems][];
    }

    /// <summary>
    /// Projects the frozen frame onto the scene snapshot from which its layout was captured.
    /// </summary>
    /// <param name="projection">
    /// The root of the matching neutral scene snapshot.
    /// </param>
    public void Write(SerializationSnapshotProjection projection)
    {
        projection.Write(SceneGraphSerialization.NAME_KEY, m_name);
        if (m_objects.Length > 0)
        {
            projection.WriteObjectArray(SceneGraphSerialization.OBJECTS_KEY, m_objects.Length, WriteObject);
        }
        if (m_systems.Length > 0)
        {
            projection.WriteObjectArray(SceneGraphSerialization.SYSTEMS_KEY, m_systems.Length, WriteSystem);
        }
    }

    internal void CaptureObject(
        int index,
        SceneObjectStructureSnapshot item,
        ulong? metadataRevision,
        ulong? transformRevision,
        Dictionary<Type, SerializationMemberMetadata[]> plans
    ) {
        GameObject owner = item.gameObject;
        ref ObjectState state = ref m_objects[index];
        if (metadataRevision is null || metadataRevision != owner.captureRevision)
        {
            state.name = owner.name;
            state.tag = owner.tag;
            state.layer = owner.layer.index;
            state.active = owner.activeSelf;
        }
        Transform transform = owner.transform;
        if (transformRevision is null || transformRevision != transform.captureRevision)
        {
            state.pose = new Pose(transform.localPosition, transform.localRotation, transform.localScale);
        }
        state.count = item.components.Count;
        for (int slot = 0; slot < item.components.Count; slot++)
        {
            GameBehavior component = item.components[slot];
            if (component is Transform)
            {
                state.transform = slot;
                continue;
            }
            state.scripts ??= new Property[item.components.Count][];
            state.scripts[slot] = Read(component, plans[component.GetType()]);
        }
    }

    internal void CaptureSystem(
        int index,
        GameSystem system,
        SerializationMemberMetadata[] members
    ) => m_systems[index] = Read(system, members);

    private void WriteObject(
        int index,
        SerializationSnapshotProjection row
    ) {
        ObjectState state = m_objects[index];
        if (state.name is not null)
        {
            row.Write(SceneGraphSerialization.NAME_KEY, state.name);
            row.Write(SceneGraphSerialization.TAG_KEY, state.tag!);
            row.Write(SceneGraphSerialization.LAYER_KEY, state.layer);
            row.Write(SceneGraphSerialization.ACTIVE_SELF_KEY, state.active);
        }
        if (state.pose is null && state.scripts is null) return;
        row.WriteObjectArray(SceneGraphSerialization.COMPONENTS_KEY, state.count, (
            slot,
            component
        ) =>
        {
            if (slot != state.transform)
            {
                WriteProperties(component, state.scripts![slot]);
            }
            else if (state.pose is { } pose)
            {
                pose.Write(component.GetObject(SceneGraphSerialization.STATE_KEY));
            }
        });
    }

    private void WriteSystem(
        int index,
        SerializationSnapshotProjection row
    ) => WriteProperties(row, m_systems[index]);

    private static Property[] Read(
        ISerializable owner,
        SerializationMemberMetadata[] members
    ) {
        var properties = new Property[members.Length];
        for (int index = 0; index < members.Length; index++)
        {
            SerializationMemberMetadata member = members[index];
            object? value = member.GetValue(owner);
            if (value is null || value.GetType() != member.type)
            {
                throw new InvalidOperationException($"Invalid scalar value for '{member.name}'.");
            }
            properties[index] = new Property(member.name, value);
        }
        return properties;
    }

    private static void WriteProperties(
        SerializationSnapshotProjection row,
        Property[] values
    ) {
        SerializationSnapshotProjection properties = row.GetObject(SceneGraphSerialization.STATE_KEY);
        foreach (Property property in values)
        {
            properties.Write(property.name, property.value);
        }
    }

    private struct ObjectState
    {
        internal string? name;
        internal string? tag;
        internal int layer;
        internal bool active;
        internal int count;
        internal int transform;
        internal Pose? pose;
        internal Property[][]? scripts;
    }

    private readonly record struct Property(
        string name,
        object value
    );

    private readonly record struct Pose(
        Vector3 position,
        Quaternion rotation,
        Vector3 scale
    ) {
        internal void Write(SerializationSnapshotProjection state)
        {
            WriteVector(state.GetObject(nameof(Transform.localPosition)), position);
            SerializationSnapshotProjection orientation = state.GetObject(nameof(Transform.localRotation));
            orientation.Write(nameof(Quaternion.x), rotation.x);
            orientation.Write(nameof(Quaternion.y), rotation.y);
            orientation.Write(nameof(Quaternion.z), rotation.z);
            orientation.Write(nameof(Quaternion.w), rotation.w);
            WriteVector(state.GetObject(nameof(Transform.localScale)), scale);
        }

        private static void WriteVector(
            SerializationSnapshotProjection value,
            Vector3 vector
        ) {
            value.Write(nameof(Vector3.x), vector.x);
            value.Write(nameof(Vector3.y), vector.y);
            value.Write(nameof(Vector3.z), vector.z);
        }
    }
}
