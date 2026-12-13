using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetSourceStore
{
    /// <summary>
    /// Reads supported native properties from an isolated project type.
    /// </summary>
    /// <param name="asset">
    /// A decoded native draft.
    /// </param>
    /// <returns>
    /// Null for built-in objects, or the detached values for the current type declaration.
    /// </returns>
    public IReadOnlyList<NativeDataField>? ReadDataFields(AssetObject asset)
    {
        if (asset is not AuthoringImportTable.DetachedAsset detached)
        {
            return null;
        }
        AuthoringDataType schema = m_assets.dataTypes.Single(item => item.id == detached.typeID);
        return m_serialization.serialization.Decode(detached.state, reader =>
        {
            List<NativeDataField> fields = [];
            foreach (AuthoringDataField member in schema.fields)
            {
                Type type = Resolve(member.shape);
                object? value = reader.Read(member.name, type);
                fields.Add(new NativeDataField(member.name, type, member.visibility, value));
            }
            return fields;
        }, m_serialization.context);
    }

    /// <summary>
    /// Updates an isolated native draft and captures its current reference dependencies.
    /// </summary>
    /// <param name="asset">
    /// Detached draft owned by the current edit.
    /// </param>
    /// <param name="name">
    /// Serialized member key.
    /// </param>
    /// <param name="value">
    /// The validated host value.
    /// </param>
    public void SetDataField(
        AssetObject asset,
        string name,
        object? value
    ) {
        if (asset is not AuthoringImportTable.DetachedAsset detached || ReadDataFields(asset) is not { } fields)
        {
            throw new ArgumentException("Expected a detached native source.", nameof(asset));
        }
        NativeDataField selected = fields.Single(field => field.name == name);
        if (!selected.writable)
        {
            throw new ArgumentException("The native field is read-only.", nameof(name));
        }
        var dependencies = new AssetDependencyCollection();
        detached.state = m_serialization.serialization.Encode(writer =>
        {
            foreach (NativeDataField field in fields)
            {
                writer.Write(field.name, field == selected ? value : field.value, field.type);
            }
        }, m_serialization.context.With(dependencies));
        detached.dependencies = dependencies.dependencies.ToArray();
    }

    private Type Resolve(string shape)
    {
        if (Guid.TryParseExact(shape, "D", out Guid id)
            && m_serialization.types.TryResolve(new TypeRef(id), out Type? asset)
            && typeof(AssetObject).IsAssignableFrom(asset)
        ) {
            return asset!;
        }
        int split = shape.IndexOf('/');
        if (split > 0)
        {
            Type element = Resolve(shape[(split + 1)..]);
            return shape[..split] switch
            {
                "array" => element.MakeArrayType(),
                "list" => typeof(List<>).MakeGenericType(element),
                "map" => typeof(Dictionary<,>).MakeGenericType(typeof(string), element),
                _ => throw new InvalidOperationException($"Unknown collection '{shape}'.")
            };
        }
        return shape switch
        {
            "Inno.Assets.AssetPath" => typeof(AssetPath),
            "System.String" => typeof(string),
            "System.Boolean" => typeof(bool),
            "System.Byte" => typeof(byte),
            "System.SByte" => typeof(sbyte),
            "System.Int16" => typeof(short),
            "System.UInt16" => typeof(ushort),
            "System.Int32" => typeof(int),
            "System.UInt32" => typeof(uint),
            "System.Int64" => typeof(long),
            "System.UInt64" => typeof(ulong),
            "System.Single" => typeof(float),
            "System.Double" => typeof(double),
            "System.Decimal" => typeof(decimal),
            "System.Guid" => typeof(Guid),
            _ => throw new InvalidOperationException($"Unsupported native field '{shape}'.")
        };
    }
}

/// <summary>
/// Carries a detached value and its verified host contract.
/// </summary>
/// <param name="name">
/// Member key.
/// </param>
/// <param name="type">
/// Engine value type.
/// </param>
/// <param name="visibility">
/// Declared member access.
/// </param>
/// <param name="value">
/// Detached property value.
/// </param>
public sealed record NativeDataField(
    string name,
    Type type,
    PropertyVisibility visibility,
    object? value
) {
    /// <summary>
    /// Gets whether the host can edit and persist this field.
    /// </summary>
    public bool writable => visibility.HasFlag(PropertyVisibility.RuntimeSet | PropertyVisibility.Deserialize);
}
