using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Converts Editor request and query values through the owning Core metadata without reflection-based member discovery.
/// </summary>
/// <remarks>
/// This infrastructure service is shared by actions and domain queries. Callers supply and pin current declarations
/// on their owner thread. Returned descriptions and JSON retain no objects, delegates, metadata or plugin generations.
/// Domain reference resolution and publication remain with their existing owners.
/// </remarks>
public sealed partial class EditorValueCodec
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
    public string WriteJson(
        object? value,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references = null
    ) => WriteJson(value, type, serialization, references, null, out _);

    /// <summary>
    /// Captures dictionary key captions using the live keys, omitting entries whose data cannot be encoded.
    /// </summary>
    /// <param name="value">
    /// The borrowed current value on the owner's thread.
    /// </param>
    /// <param name="type">
    /// The current declared type.
    /// </param>
    /// <param name="serialization">
    /// The active Core metadata registry.
    /// </param>
    /// <param name="references">
    /// The optional domain reference representation.
    /// </param>
    /// <returns>
    /// A detached read projection. An incomplete projection is unsuitable for replacement edits.
    /// </returns>
    [ScriptingApiIgnore]
    public EditorValueInspection InspectValue(
        object? value,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references = null
    ) {
        var inspection = new InspectionCapture();
        string json = WriteJson(value, type, serialization, references, inspection, out var contracts);
        return new EditorValueInspection(json, new ReadOnlyDictionary<string, string?>(inspection.captions), inspection.isComplete)
        {
            convertedContracts = contracts
        };
    }

    /// <summary>
    /// Identifies a child value by escaping one segment of its inspection path.
    /// </summary>
    /// <param name="path">
    /// The parent path, or the empty string at the root.
    /// </param>
    /// <param name="segment">
    /// The serialized member name, sequence index or encoded dictionary key.
    /// </param>
    /// <returns>
    /// The child path in the detached inspection snapshot.
    /// </returns>
    [ScriptingApiIgnore]
    public string InspectionChildPath(
        string path,
        string segment
    ) => path + "/" + segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    /// <summary>
    /// Captures a strict property value and any converter-defined contracts in one traversal.
    /// </summary>
    /// <param name="value">
    /// Current value borrowed for this operation.
    /// </param>
    /// <param name="type">
    /// Exact owner declaration.
    /// </param>
    /// <param name="serialization">
    /// Registry for the current generation.
    /// </param>
    /// <param name="references">
    /// Owner-specific reference representation.
    /// </param>
    /// <param name="convertedContracts">
    /// Complete neutral contracts when a converter supplied fields, otherwise null to reuse the declared shape.
    /// </param>
    /// <returns>
    /// Bounded JSON suitable for exact comparisons and replacement.
    /// </returns>
    [ScriptingApiIgnore]
    public string CaptureJson(
        object? value,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        out IReadOnlyList<EditorActionValueContract>? convertedContracts
    ) => WriteJson(value, type, serialization, references, null, out convertedContracts);

    private string WriteJson(
        object? value,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        InspectionCapture? inspection,
        out IReadOnlyList<EditorActionValueContract>? convertedContracts
    ) {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(serialization);
        var bytes = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(bytes, new JsonWriterOptions { MaxDepth = 64 });
        var active = new ValueTraversal();
        int remaining = 100_000;
        WriteValue(writer, value, type, serialization, references, active, ref remaining, inspection);
        writer.Flush();
        string result = Encoding.UTF8.GetString(bytes.WrittenSpan);
        if (result.Length > 1_048_576)
        {
            throw new InvalidOperationException("The structured value exceeds the character limit.");
        }
        convertedContracts = active.converted is null ? null : Describe(type, serialization, active.converted);
        return result;
    }

    private void WriteValue(
        Utf8JsonWriter writer,
        object? value,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        ValueTraversal active,
        ref int remaining,
        InspectionCapture? inspection,
        string path = ""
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
            if (type.IsValueType && serialization.CaptureConvertedFields(type, value) is { } fields)
            {
                active.Observe(type, fields);
                writer.WriteStartObject();
                foreach (SerializationField field in fields)
                {
                    writer.WritePropertyName(field.name);
                    string child = inspection is null ? string.Empty : InspectionChildPath(path, field.name);
                    WriteValue(writer, field.value, field.type, serialization, references, active, ref remaining, inspection, child);
                }
                writer.WriteEndObject();
                return;
            }
            SerializationTypeMetadata metadata = serialization.GetMetadata(type);
            if (metadata.requiresConverter)
            {
                throw new NotSupportedException("An explicit converter owns this value's representation.");
            }
            if (metadata.collection is SerializationCollectionMetadata collection)
            {
                WriteCollection(writer, value, collection, serialization, references, active, ref remaining, inspection, path);
                return;
            }
            if (inspection is not null && !type.IsValueType && !typeof(ISerializable).IsAssignableFrom(type))
            {
                throw new NotSupportedException("The type has no structured serialization contract.");
            }
            writer.WriteStartObject();
            foreach (SerializationMemberMetadata member in metadata.members)
            {
                if ((member.visibility & PropertyVisibility.Serialize) == 0)
                {
                    continue;
                }
                writer.WritePropertyName(member.name);
                string child = inspection is null ? string.Empty : InspectionChildPath(path, member.name);
                WriteValue(
                    writer,
                    member.GetValue(value),
                    member.type,
                    serialization,
                    references,
                    active,
                    ref remaining,
                    inspection,
                    child
                );
            }
            writer.WriteEndObject();
        }
        finally
        {
            active.Remove(value);
        }
    }

    private void WriteCollection(
        Utf8JsonWriter writer,
        object value,
        SerializationCollectionMetadata collection,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        ValueTraversal active,
        ref int remaining,
        InspectionCapture? inspection,
        string path
    ) {
        if (collection.keyType is null)
        {
            writer.WriteStartArray();
            int index = 0;
            foreach (object? item in (IEnumerable)value)
            {
                string child = inspection is null ? string.Empty : InspectionChildPath(path, index.ToString(CultureInfo.InvariantCulture));
                WriteValue(writer, item, collection.elementType, serialization, references, active, ref remaining, inspection, child);
                index++;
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
            if (writer.BytesCommitted + writer.BytesPending > 4_194_304)
            {
                throw new InvalidOperationException("The structured value exceeds capture limits.");
            }
            if (inspection is not null)
            {
                WriteInspectionEntry(writer, pair, collection, serialization, references, active, ref remaining, inspection, path);
                continue;
            }
            if (named)
            {
                writer.WritePropertyName((string)pair.Key!);
            }
            else
            {
                writer.WriteStartObject();
                writer.WritePropertyName("key");
                WriteValue(writer, pair.Key, collection.keyType, serialization, references, active, ref remaining, inspection);
                writer.WritePropertyName("value");
            }
            WriteValue(writer, pair.Value, collection.elementType, serialization, references, active, ref remaining, inspection);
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

    private void WriteInspectionEntry(
        Utf8JsonWriter writer,
        KeyValuePair<object?, object?> pair,
        SerializationCollectionMetadata collection,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        ValueTraversal active,
        ref int remaining,
        InspectionCapture inspection,
        string path
    ) {
        bool named = collection.keyType == typeof(string);
        var buffer = new ArrayBufferWriter<byte>();
        using var entry = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = Math.Max(1, 64 - writer.CurrentDepth) });
        string child;
        try
        {
            if (named)
            {
                child = InspectionChildPath(path, (string)pair.Key!);
            }
            else
            {
                entry.WriteStartObject();
                entry.WritePropertyName("key");
                entry.Flush();
                int start = buffer.WrittenCount;
                WriteValue(entry, pair.Key, collection.keyType!, serialization, references, active, ref remaining, null);
                entry.Flush();
                string key = Encoding.UTF8.GetString(buffer.WrittenSpan[start..]);
                child = InspectionChildPath(path, key);
                entry.WritePropertyName("value");
            }
            WriteValue(entry, pair.Value, collection.elementType, serialization, references, active, ref remaining, inspection, child);
            if (!named)
            {
                entry.WriteEndObject();
            }
            entry.Flush();
        }
        catch (Exception error) when (
            remaining >= 0 && error is not OutOfMemoryException && RetirementPendingException.Find(error) is null
        )
        {
            inspection.isComplete = false;
            return;
        }

        if (named)
        {
            writer.WritePropertyName((string)pair.Key!);
        }
        else
        {
            try
            {
                inspection.captions[child] = pair.Key?.ToString();
            }
            catch (Exception error) when (error is not OutOfMemoryException && RetirementPendingException.Find(error) is null)
            {
                inspection.captions[child] = null;
            }
        }
        writer.WriteRawValue(buffer.WrittenSpan);
    }

    private static string ContractName(Type? type)
        => type is null ? string.Empty : $"{type.Assembly.GetName().Name}/{type.FullName ?? type.Name}";

    private sealed class ValueTraversal : HashSet<object>
    {
        internal ValueTraversal()
            : base(ReferenceEqualityComparer.Instance) {}

        internal Dictionary<Type, IReadOnlyList<SerializationField>>? converted { get; private set; }

        internal void Observe(
            Type type,
            IReadOnlyList<SerializationField> fields
        ) {
            converted ??= [];
            if (converted.TryAdd(type, fields))
            {
                return;
            }
            IReadOnlyList<SerializationField> previous = converted[type];
            if (previous.Count == fields.Count)
            {
                for (int i = 0; i < fields.Count; i++)
                {
                    if (previous[i].name != fields[i].name || previous[i].type != fields[i].type)
                    {
                        throw new NotSupportedException("Converter fields vary within a single property.");
                    }
                }
                return;
            }
            throw new NotSupportedException("Converter fields vary within a single property.");
        }
    }

    private sealed class InspectionCapture
    {
        internal Dictionary<string, string?> captions { get; } = new(StringComparer.Ordinal);
        internal bool isComplete { get; set; } = true;
    }
}
