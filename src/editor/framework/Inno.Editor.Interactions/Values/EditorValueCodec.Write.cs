using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

/// <summary>
/// Converts Editor request and query values through the owning Core metadata without reflection-based member discovery.
/// </summary>
/// <remarks>
/// This infrastructure service is shared by actions and domain queries. Callers supply and pin current declarations
/// on their owner thread. Returned descriptions and JSON retain no objects, delegates, metadata or plugin generations.
/// Domain reference resolution and publication remain with their existing owners.
/// </remarks>
public static partial class EditorValueCodec
{
    /// <summary>
    /// Captures a borrowed value as bounded JSON using the same declared shape accepted by ReadJson.
    /// </summary>
    /// <param name="value">
    /// Borrowed current value, including null when permitted by its declaration.
    /// </param>
    /// <param name="type">
    /// Exact current value declaration supplied by the domain owner.
    /// </param>
    /// <param name="serialization">
    /// The owning registry, pinned by the caller for the duration of capture.
    /// </param>
    /// <param name="references">
    /// Optional domain reference representation. Identity objects require it and are never traversed as data.
    /// </param>
    /// <returns>
    /// Immutable JSON of at most 1,048,576 characters, 64 nesting levels and 100,000 values.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The value is incompatible, cyclic or exceeds capture limits.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// A converter owns the value shape or reference representation is unavailable.
    /// </exception>
    public static string WriteJson(
        object? value,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references = null
    ) {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(serialization);
        var bytes = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(bytes, new JsonWriterOptions { MaxDepth = 64 });
        var active = new HashSet<object>(ReferenceEqualityComparer.Instance);
        int remaining = 100_000;
        WriteValue(writer, value, type, serialization, references, active, ref remaining);
        writer.Flush();
        string result = Encoding.UTF8.GetString(bytes.WrittenSpan);
        if (result.Length > 1_048_576)
        {
            throw new InvalidOperationException("The structured value exceeds the character limit.");
        }
        return result;
    }

    private static void WriteValue(
        Utf8JsonWriter writer,
        object? value,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        HashSet<object> active,
        ref int remaining
    ) {
        if (--remaining < 0 || writer.BytesCommitted + writer.BytesPending > 4_194_304)
        {
            throw new InvalidOperationException("The structured value exceeds capture limits.");
        }
        Type? underlying = Nullable.GetUnderlyingType(type);
        if (value is null)
        {
            if (type.IsValueType && underlying is null)
            {
                throw new InvalidOperationException("A non-nullable value cannot be null.");
            }
            writer.WriteNullValue();
            return;
        }
        type = underlying ?? type;
        if (!type.IsInstanceOfType(value))
        {
            throw new InvalidOperationException("The value does not satisfy its declaration.");
        }
        if (value is IdentityObject)
        {
            writer.WriteStringValue(
                (references ?? throw new NotSupportedException("This value owner has no reference representation.")).Write(value)
            );
            return;
        }
        if (value is string text)
        {
            if (text.Length > 1_048_576)
            {
                throw new InvalidOperationException("The structured string exceeds the character limit.");
            }
            writer.WriteStringValue(text);
            return;
        }
        if (value is char character)
        {
            writer.WriteStringValue(character.ToString());
            return;
        }
        if (value is bool flag)
        {
            writer.WriteBooleanValue(flag);
            return;
        }
        if (value is Guid id)
        {
            writer.WriteStringValue(id);
            return;
        }
        if (value is TypeRef reference)
        {
            writer.WriteStringValue(reference.stableID);
            return;
        }
        if (value is byte[] data)
        {
            if (data.Length > 786_432)
            {
                throw new InvalidOperationException("The structured binary value exceeds the character limit.");
            }
            writer.WriteBase64StringValue(data);
            return;
        }
        if (type.IsEnum)
        {
            writer.WriteStringValue(value.ToString());
            return;
        }
        if (type.IsPrimitive || type == typeof(decimal))
        {
            writer.WriteRawValue(Convert.ToString(value, CultureInfo.InvariantCulture)!);
            return;
        }
        if (!active.Add(value))
        {
            throw new InvalidOperationException("Structured values cannot contain data cycles.");
        }
        try
        {
            SerializationTypeMetadata metadata = serialization.GetMetadata(type);
            if (metadata.requiresConverter)
            {
                throw new NotSupportedException("An explicit converter owns this value's representation.");
            }
            if (metadata.collection is SerializationCollectionMetadata collection)
            {
                WriteCollection(writer, value, collection, serialization, references, active, ref remaining);
                return;
            }
            writer.WriteStartObject();
            foreach (SerializationMemberMetadata member in metadata.members)
            {
                if ((member.visibility & PropertyVisibility.Serialize) == 0)
                {
                    continue;
                }
                writer.WritePropertyName(member.name);
                WriteValue(writer, member.GetValue(value), member.type, serialization, references, active, ref remaining);
            }
            writer.WriteEndObject();
        }
        finally
        {
            active.Remove(value);
        }
    }

    private static void WriteCollection(
        Utf8JsonWriter writer,
        object value,
        SerializationCollectionMetadata collection,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        HashSet<object> active,
        ref int remaining
    ) {
        if (collection.keyType is null)
        {
            writer.WriteStartArray();
            foreach (object? item in (IEnumerable)value)
            {
                WriteValue(writer, item, collection.elementType, serialization, references, active, ref remaining);
            }
            writer.WriteEndArray();
            return;
        }
        bool named = collection.keyType == typeof(string);
        if (named)
        {
            writer.WriteStartObject();
        }
        else
        {
            writer.WriteStartArray();
        }
        foreach (KeyValuePair<object?, object?> pair in collection.enumerateMap!(value))
        {
            if (named)
            {
                writer.WritePropertyName((string)pair.Key!);
            }
            else
            {
                writer.WriteStartObject();
                writer.WritePropertyName("key");
                WriteValue(writer, pair.Key, collection.keyType, serialization, references, active, ref remaining);
                writer.WritePropertyName("value");
            }
            WriteValue(writer, pair.Value, collection.elementType, serialization, references, active, ref remaining);
            if (!named)
            {
                writer.WriteEndObject();
            }
        }
        if (named)
        {
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteEndArray();
        }
    }

    private static string ContractName(Type? type)
        => type is null ? string.Empty : $"{type.Assembly.GetName().Name}/{type.FullName ?? type.Name}";
}
