using System;
using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Core.Serialization;

public sealed partial class SerializationRegistry
{
    /// <summary>
    /// Checks whether a value declaration has an exact converter in the current generation.
    /// </summary>
    /// <param name="type">
    /// Borrowed field declaration.
    /// </param>
    /// <returns>
    /// True for value types whose own converter defines their representation.
    /// </returns>
    [ScriptingApiIgnore]
    public bool HasValueConverter(Type type)
    {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(type);
        return type.IsValueType && m_converters.Resolve(type)?.targetType == type;
    }

    /// <summary>
    /// Captures the named typed writes of an exact value-type converter without encoding child values.
    /// </summary>
    /// <param name="type">
    /// Current declared non-nullable type.
    /// </param>
    /// <param name="value">
    /// Current value, or null to describe the default value of an unpopulated declaration. The caller owns its generation and any referenced objects.
    /// </param>
    /// <returns>
    /// Borrowed fields in converter order, or null for the ordinary metadata path.
    /// Consume synchronously and release all fields before retiring the owning generation.
    /// </returns>
    /// <remarks>
    /// Only flat sequences of named Write calls are supported. Their values may themselves be structured.
    /// Context-dependent data and anonymous storage nodes do not define a field contract.
    /// </remarks>
    [ScriptingApiIgnore]
    public IReadOnlyList<SerializationField>? CaptureConvertedFields(
        Type type,
        object? value = null
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(type);
        using ConverterRegistryLease lease = m_converters.Capture();
        if (!type.IsValueType || lease.Resolve(type) is not { } converter || converter.targetType != type)
        {
            return null;
        }
        var operation = new SerializationOperation(SerializationContext.empty, lease) { isFieldProjection = true };
        try
        {
            value ??= converter.defaultValue ?? throw new InvalidOperationException("The converter requires a value type.");
            ObjectSerializationNode node = (ObjectSerializationNode)converter.Write(operation, "$", type, value, null);
            var fields = new SerializationField[node.values.Count];
            int index = 0;
            foreach ((string name, SerializationNode child) in node.values)
            {
                if (child is not ProjectedFieldNode field)
                {
                    throw new NotSupportedException("A converter must expose named typed values for field projection.");
                }
                fields[index++] = new SerializationField(name, field.type, field.value);
            }
            return fields;
        }
        finally
        {
            operation.Fail();
        }
    }

    /// <summary>
    /// Restores one detached value using the current converter's declared reads.
    /// </summary>
    /// <param name="type">
    /// Exact non-nullable value type from the current declaration.
    /// </param>
    /// <param name="names">
    /// Unique supplied names. Unknown and unused inputs are rejected.
    /// </param>
    /// <param name="read">
    /// Synchronous field decoder. The converter supplies the required type for each name.
    /// </param>
    /// <returns>
    /// A complete candidate, or null when the declaration has no exact value-type converter.
    /// </returns>
    [ScriptingApiIgnore]
    public object? RestoreConvertedFields(
        Type type,
        IEnumerable<string> names,
        Func<string, Type, object?> read
    ) {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(read);
        using ConverterRegistryLease lease = m_converters.Capture();
        if (!type.IsValueType || lease.Resolve(type) is not { } converter || converter.targetType != type)
        {
            return null;
        }
        var node = new ObjectSerializationNode();
        foreach (string name in names)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (node.values.Count >= 100_000 || !node.values.TryAdd(name, new ProjectedInputNode(name, read)))
            {
                throw new ArgumentException("Duplicate or excessive converter fields.", nameof(names));
            }
        }
        var operation = new SerializationOperation(SerializationContext.empty, lease) { isFieldProjection = true };
        try
        {
            object result = converter.Read(operation, "$", type, node);
            foreach ((string name, SerializationNode child) in node.values)
            {
                if (child is not ProjectedInputNode { consumed: true })
                {
                    throw new ArgumentException($"Unexpected converter field '{name}'.", nameof(names));
                }
            }
            return result;
        }
        finally
        {
            operation.Fail();
        }
    }
}
