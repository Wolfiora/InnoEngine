using System;
using System.Collections.Generic;
using System.IO;

namespace Inno.Core.Serialization;

/// <summary>
/// Projects existing scalar fields of a frozen object for a single encoding. Structural edits,
/// converters and live property access are outside this operation.
/// </summary>
public readonly ref struct SerializationSnapshotProjection
{
    private readonly SerializationNode m_source;
    private readonly int m_offset;
    private readonly bool m_insideProperty;
    private readonly List<BinarySerializationFormat.Replacement> m_changes;

    internal SerializationSnapshotProjection(ObjectSerializationNode root)
        : this(root, BinarySerializationFormat.headerSize, false, []) {}

    private SerializationSnapshotProjection(
        SerializationNode source,
        int offset,
        bool insideProperty,
        List<BinarySerializationFormat.Replacement> changes
    ) {
        m_source = source;
        m_offset = offset;
        m_insideProperty = insideProperty;
        m_changes = changes;
    }

    /// <summary>
    /// Replaces a scalar with a value of the same type. Nested property payloads must retain their encoded size.
    /// </summary>
    /// <typeparam name="T">
    /// Scalar value type.
    /// </typeparam>
    /// <param name="name">
    /// Existing field name.
    /// </param>
    /// <param name="value">
    /// Detached, non-null primitive value.
    /// </param>
    public void Write<T>(
        string name,
        T value
    ) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        SerializationNode current = Read(name);
        if (current is not ScalarSerializationNode scalar
            || scalar.value.GetType() != (typeof(T).IsValueType ? typeof(T) : value.GetType())
        ) {
            throw new InvalidDataException($"Snapshot field '{name}' has a different scalar type.");
        }
        bool equal = typeof(T).IsValueType
                     ? SerializationNodeReuse.SameScalar(value, scalar.value)
                     : SerializationNodeReuse.SameScalar((object)value, scalar.value);
        if (!equal)
        {
            m_changes.Add(new BinarySerializationFormat.Replacement(MemberOffset(name), scalar.value, value, m_insideProperty));
        }
    }

    /// <summary>
    /// Projects a structured field or an independently encoded property block.
    /// </summary>
    /// <param name="name">
    /// Existing object or property block name.
    /// </param>
    /// <returns>
    /// A scoped view of the nested object.
    /// </returns>
    public SerializationSnapshotProjection GetObject(string name)
    {
        SerializationNode child = Read(name);
        if (child is not (ObjectSerializationNode or BinarySerializationNode { properties.hasConverters: false }))
        {
            throw new InvalidDataException($"Snapshot field '{name}' has no detached property data.");
        }
        return new SerializationSnapshotProjection(
            child,
            MemberOffset(name),
            m_insideProperty || child is BinarySerializationNode,
            m_changes
        );
    }

    /// <summary>
    /// Visits the existing rows in order without adding or removing entries.
    /// </summary>
    /// <param name="name">
    /// Existing array name.
    /// </param>
    /// <param name="count">
    /// Expected number of object rows.
    /// </param>
    /// <param name="project">
    /// Synchronous callback for each index and its scoped row.
    /// </param>
    public void WriteObjectArray(
        string name,
        int count,
        Action<int, SerializationSnapshotProjection> project
    ) {
        ArgumentNullException.ThrowIfNull(project);
        if (Read(name) is not ArraySerializationNode array || array.values.Count != count)
        {
            throw new InvalidDataException($"Snapshot array '{name}' has a different shape.");
        }
        int offset = BinarySerializationFormat.PayloadOffset(MemberOffset(name));
        for (int index = 0; index < count; index++)
        {
            if (array.values[index] is not ObjectSerializationNode row)
            {
                throw new InvalidDataException($"Snapshot array '{name}' requires object rows.");
            }
            project(index, new SerializationSnapshotProjection(row, offset, m_insideProperty, m_changes));
            offset = checked(offset + BinarySerializationFormat.GetEncodedSize(row));
        }
    }

    internal byte[] Encode(int maximumBytes) => new BinarySerializationFormat().EncodeProjected(m_source, m_changes, maximumBytes);

    private SerializationNode Read(string name)
    {
        if (m_source is ObjectSerializationNode owner && owner.values.TryGetValue(name, out SerializationNode? value))
        {
            return value;
        }
        if (m_source is BinarySerializationNode { properties: { } properties })
        {
            foreach ((string key, SerializationNode member) in properties.members)
            {
                if (key == name) return member;
            }
        }
        throw new InvalidDataException($"Missing snapshot field '{name}'.");
    }

    private int MemberOffset(string name)
        => m_source is BinarySerializationNode { properties: { } properties }
           ? PropertySnapshotBinaryFormat.MemberOffset(BinarySerializationFormat.PayloadOffset(m_offset), properties, name)
           : BinarySerializationFormat.MemberOffset(m_offset, (ObjectSerializationNode)m_source, name);
}
