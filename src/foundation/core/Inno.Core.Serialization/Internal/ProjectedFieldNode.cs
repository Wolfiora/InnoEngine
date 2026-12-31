using System;

namespace Inno.Core.Serialization;

internal sealed record ProjectedFieldNode(
    Type type,
    object? value
) : SerializationNode;

internal sealed record ProjectedInputNode(
    string name,
    Func<string, Type, object?> decode
) : SerializationNode
{
    private Type? m_type;
    private object? m_value;

    internal bool consumed => m_type is not null;

    internal object? Read(Type type)
    {
        if (m_type is null)
        {
            m_value = decode(name, type);
            m_type = type;
        }
        if (type != m_type || (m_value is null
                               ? type.IsValueType && Nullable.GetUnderlyingType(type) is null
                               : !type.IsInstanceOfType(m_value))
        ) {
            throw new InvalidOperationException($"Incompatible converter field '{name}'.");
        }
        return m_value;
    }
}
