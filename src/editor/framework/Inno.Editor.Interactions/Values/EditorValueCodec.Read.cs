using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

public sealed partial class EditorValueCodec
{
    /// <summary>
    /// Decodes bounded structured data against an exact current declaration and Core metadata.
    /// </summary>
    /// <param name="json">
    /// Caller-owned JSON with at most 1,048,576 characters, 64 levels and 100,000 values.
    /// </param>
    /// <param name="type">
    /// Borrowed declared type supplied by the domain owner, never selected by a JSON type name.
    /// </param>
    /// <param name="serialization">
    /// The owning registry whose generation the caller pins across this synchronous operation.
    /// </param>
    /// <param name="references">
    /// Optional owner-specific identity resolver; identity values are rejected when it is absent.
    /// </param>
    /// <returns>
    /// A detached data candidate that may borrow canonical references; null is allowed by nullable declarations.
    /// </returns>
    /// <remarks>
    /// Call on the domain owner thread. No value is assigned to a live target. Invalid data throws before publication;
    /// converter-owned shapes require their owner's explicit representation. Neither types nor resolvers are retained.
    /// </remarks>
    public object? ReadJson(
        string json,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references = null
    ) {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(serialization);
        if (json.Length > 1_048_576)
        {
            throw new ArgumentException("An action argument exceeds the one-megacharacter limit.", nameof(json));
        }
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        int remaining = 100_000;
        return ReadValue(document.RootElement, type, serialization, references, "$", ref remaining);
    }

    private static object? ReadValue(
        JsonElement value,
        Type type,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        string path,
        ref int remaining
    ) {
        if (--remaining < 0)
        {
            throw new ArgumentException("The action argument exceeds the value-count limit.");
        }
        Type? underlying = Nullable.GetUnderlyingType(type);
        if (value.ValueKind == JsonValueKind.Null)
        {
            return !type.IsValueType || underlying is not null
                   ? null
                   : throw new ArgumentException($"{path} cannot be null.");
        }
        type = underlying ?? type;
        try
        {
            if (typeof(IdentityObject).IsAssignableFrom(type))
            {
                object resolved = (references ?? throw new NotSupportedException("This value owner has no reference resolver."))
                    .Read(type, value.GetString()!);
                return type.IsInstanceOfType(resolved)
                       ? resolved
                       : throw new ArgumentException("The resolved reference does not satisfy its declared type.");
            }
            if (type == typeof(string))
            {
                return value.GetString();
            }
            if (type == typeof(char))
            {
                string text = value.GetString()!;
                return text.Length == 1 ? text[0] : throw new ArgumentException("One character is required.");
            }
            if (type == typeof(bool))
            {
                return value.GetBoolean();
            }
            if (type == typeof(Guid))
            {
                return value.GetGuid();
            }
            if (type == typeof(TypeRef))
            {
                return new TypeRef(value.GetGuid());
            }
            if (type == typeof(byte[]))
            {
                return value.GetBytesFromBase64();
            }
            if (type.IsEnum)
            {
                string name = value.GetString()!;
                string[] declared = Enum.GetNames(type);
                if (name.Split(',').Any(part => !declared.Contains(part.Trim(), StringComparer.Ordinal)))
                {
                    throw new ArgumentException("Enum values require declared names.");
                }
                if (name.Contains(',') && !type.IsDefined(typeof(FlagsAttribute), inherit: false))
                {
                    throw new ArgumentException("Only flag enums accept combined names.");
                }
                return Enum.Parse(type, name, ignoreCase: false);
            }
            if (type.IsPrimitive || type == typeof(decimal))
            {
                if (value.ValueKind != JsonValueKind.Number)
                {
                    throw new ArgumentException("A JSON number is required.");
                }
                object number = type == typeof(decimal)
                                ? value.GetDecimal()
                                : Convert.ChangeType(value.GetRawText(), type, CultureInfo.InvariantCulture);
                if (number is float single && !float.IsFinite(single) || number is double scalar && !double.IsFinite(scalar))
                {
                    throw new ArgumentException("A finite number is required.");
                }
                return number;
            }
            if (type.IsValueType && value.ValueKind == JsonValueKind.Object)
            {
                int budget = remaining;
                object? converted = serialization.RestoreConvertedFields(
                    type,
                    value.EnumerateObject().Select(static field => field.Name),
                    (
                        name,
                        fieldType
                    ) => ReadValue(
                        value.GetProperty(name),
                        fieldType,
                        serialization,
                        references,
                        path + "." + name,
                        ref budget
                    )
                );
                if (converted is not null)
                {
                    remaining = budget;
                    return converted;
                }
            }
            SerializationTypeMetadata metadata = serialization.GetMetadata(type);
            if (metadata.requiresConverter)
            {
                throw new NotSupportedException("An explicit converter owns this parameter; no structural JSON contract is available.");
            }
            return metadata.collection is SerializationCollectionMetadata collection
                   ? ReadCollection(value, collection, serialization, references, path, ref remaining, type)
                   : ReadObject(value, metadata, serialization, references, path, ref remaining);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidOperationException)
        {
            throw new ArgumentException($"{path} does not satisfy '{type.FullName}': {exception.Message}", exception);
        }
    }

    private static object ReadObject(
        JsonElement value,
        SerializationTypeMetadata metadata,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        string path,
        ref int remaining
    ) {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"{path} requires a JSON object.");
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        List<(SerializationMemberMetadata member, object? value)> supplied = [];
        foreach (JsonProperty field in value.EnumerateObject())
        {
            if (!seen.Add(field.Name))
            {
                throw new ArgumentException($"{path}.{field.Name} is repeated.");
            }
            SerializationMemberMetadata member = metadata.members.SingleOrDefault(member => member.name == field.Name)
                                                 ?? throw new ArgumentException($"{path}.{field.Name} is not a declared parameter.");
            PropertyVisibility required = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
            if ((member.visibility & required) != required)
            {
                throw new ArgumentException($"{path}.{field.Name} is not an input parameter.");
            }
            supplied.Add((member, ReadValue(field.Value, member.type, serialization, references, path + "." + field.Name, ref remaining)));
        }
        object target = metadata.CreateInstance();
        foreach ((SerializationMemberMetadata member, object? candidate) in supplied)
        {
            member.SetValue(target, candidate);
        }
        return target;
    }

    private static object ReadCollection(
        JsonElement value,
        SerializationCollectionMetadata collection,
        SerializationRegistry serialization,
        IEditorValueReferences? references,
        string path,
        ref int remaining,
        Type type
    ) {
        if (collection.keyType is null)
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException($"{path} requires a JSON array.");
            }
            List<object?> entries = [];
            int index = 0;
            foreach (JsonElement element in value.EnumerateArray())
            {
                entries.Add(ReadValue(element, collection.elementType, serialization, references, $"{path}[{index++}]", ref remaining));
            }
            object sequence = collection.buildSequence!(entries);
            if (IsSet(type))
            {
                if (((IEnumerable)sequence).Cast<object?>().Count() != entries.Count)
                {
                    throw new ArgumentException($"{path} cannot contain duplicate values.");
                }
                ValidateSetNames(entries, collection.elementType, serialization, path);
            }
            return sequence;
        }
        List<KeyValuePair<object?, object?>> pairs = [];
        if (collection.keyType == typeof(string) && value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    throw new ArgumentException($"{path}.{property.Name} is repeated.");
                }
                pairs.Add(
                    new KeyValuePair<object?, object?>(
                        property.Name,
                        ReadValue(
                            property.Value,
                            collection.elementType,
                            serialization,
                            references,
                            path + "." + property.Name,
                            ref remaining
                        )
                    )
                );
            }
        }
        else
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException($"{path} requires key/value entries.");
            }
            int index = 0;
            foreach (JsonElement pair in value.EnumerateArray())
            {
                JsonProperty[] fields = pair.EnumerateObject().ToArray();
                if (fields.Length != 2 || fields.Count(field => field.Name == "key") != 1
                    || fields.Count(field => field.Name == "value") != 1
                ) {
                    throw new ArgumentException($"{path}[{index}] requires exactly key and value.");
                }
                pairs.Add(
                    new KeyValuePair<object?, object?>(
                        ReadValue(
                            pair.GetProperty("key"),
                            collection.keyType,
                            serialization,
                            references,
                            $"{path}[{index}].key",
                            ref remaining
                        ),
                        ReadValue(
                            pair.GetProperty("value"),
                            collection.elementType,
                            serialization,
                            references,
                            $"{path}[{index}].value",
                            ref remaining
                        )
                    )
                );
                index++;
            }
        }
        return collection.buildMap!(pairs);
    }

    private static void ValidateSetNames(
        IReadOnlyList<object?> entries,
        Type type,
        SerializationRegistry serialization,
        string path
    ) {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (entries.Count < 2
            || type.IsEnum
            || ParameterKind(type) != EditorActionValueKind.Opaque
            || serialization.HasValueConverter(type)
        ) {
            return;
        }
        SerializationTypeMetadata metadata = serialization.GetMetadata(type);
        if (metadata.requiresConverter || metadata.collection is not null)
        {
            return;
        }
        SerializationMemberMetadata? member = FindName("name") ?? FindName("property");
        if (member is null)
        {
            return;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (object? entry in entries)
        {
            if (entry is not null && member.GetValue(entry) is string name && !string.IsNullOrWhiteSpace(name) && !names.Add(name))
            {
                throw new ArgumentException($"{path} cannot contain duplicate names.");
            }
        }

        SerializationMemberMetadata? FindName(string key)
        {
            foreach (SerializationMemberMetadata candidate in metadata.members)
            {
                if (candidate.type == typeof(string) && (candidate.visibility & PropertyVisibility.Serialize) != 0
                    && string.Equals(candidate.name, key, StringComparison.OrdinalIgnoreCase)
                ) {
                    return candidate;
                }
            }
            return null;
        }
    }
}
