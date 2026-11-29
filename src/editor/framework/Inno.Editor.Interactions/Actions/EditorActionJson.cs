using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions;

internal static class EditorActionJson
{
    internal static object Read(
        string json,
        Type type,
        SerializationRegistry serialization
    ) {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > 1_048_576)
        {
            throw new ArgumentException("An action argument exceeds the one-megacharacter limit.", nameof(json));
        }
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        int remaining = 100_000;
        return ReadValue(document.RootElement, type, serialization, "$", ref remaining)
               ?? throw new ArgumentException("The root action argument cannot be null.", nameof(json));
    }

    private static object? ReadValue(
        JsonElement value,
        Type type,
        SerializationRegistry serialization,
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
                object number = Convert.ChangeType(value.GetRawText(), type, CultureInfo.InvariantCulture);
                if (number is float single && !float.IsFinite(single) || number is double scalar && !double.IsFinite(scalar))
                {
                    throw new ArgumentException("A finite number is required.");
                }
                return number;
            }
            SerializationTypeMetadata metadata = serialization.GetMetadata(type);
            if (metadata.requiresConverter)
            {
                throw new NotSupportedException("An explicit converter owns this parameter; no structural JSON contract is available.");
            }
            return metadata.collection is SerializationCollectionMetadata collection
                   ? ReadCollection(value, collection, serialization, path, ref remaining)
                   : ReadObject(value, metadata, serialization, path, ref remaining);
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
            supplied.Add((member, ReadValue(field.Value, member.type, serialization, path + "." + field.Name, ref remaining)));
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
        string path,
        ref int remaining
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
                entries.Add(ReadValue(element, collection.elementType, serialization, $"{path}[{index++}]", ref remaining));
            }
            return collection.buildSequence!(entries);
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
                        ReadValue(property.Value, collection.elementType, serialization, path + "." + property.Name, ref remaining)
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
                        ReadValue(pair.GetProperty("key"), collection.keyType, serialization, $"{path}[{index}].key", ref remaining),
                        ReadValue(pair.GetProperty("value"), collection.elementType, serialization, $"{path}[{index}].value", ref remaining)
                    )
                );
                index++;
            }
        }
        return collection.buildMap!(pairs);
    }
}
