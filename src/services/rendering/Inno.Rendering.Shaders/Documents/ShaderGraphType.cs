using System;
using System.Linq;
using Inno.Core.Serialization;

namespace Inno.Rendering.Shaders;

/// <summary>
/// Persists a complete shader type as neutral native-serializable data, without extension instances.
/// </summary>
public sealed class ShaderGraphType : ISerializable
{
    /// <summary>
    /// Creates the default serializable descriptor.
    /// </summary>
    public ShaderGraphType() {}

    /// <summary>
    /// Captures a full immutable source type as reload-safe authoring data.
    /// </summary>
    /// <param name="type">
    /// Atomic, aggregate or storage type to capture.
    /// </param>
    public ShaderGraphType(ShaderSourceType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        this.id = type.id;
        this.element = type.elementType is null ? null : new ShaderGraphType(type.elementType);
        this.length = type.elementCount;
        this.fieldNames = type.fields.Select(static field => field.name).ToArray();
        this.fieldTypes = type.fields.Select(static field => new ShaderGraphType(field.type)).ToArray();
        if (type.storage is ShaderStorageType storage)
        {
            this.isStorage = true;
            this.isImage = storage.isImage;
            this.access = storage.access;
            this.dimension = storage.dimension;
            this.isArray = storage.array;
            if (storage.isImage)
            {
                this.format = storage.format!.Value;
            }
            else
            {
                this.storageElement = new ShaderGraphType(storage.valueType);
            }
        }
    }

    /// <summary>
    /// Gets or sets the atomic or nominal structure type identity.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = "float4";

    /// <summary>
    /// Gets or sets the fixed array element type, or null for a non-array.
    /// </summary>
    [SerializableProperty]
    public ShaderGraphType? element { get; set; }

    /// <summary>
    /// Gets or sets the fixed array length.
    /// </summary>
    [SerializableProperty]
    public int length { get; set; }

    /// <summary>
    /// Gets or sets ordered structure member names.
    /// </summary>
    [SerializableProperty]
    public string[] fieldNames { get; set; } = [];

    /// <summary>
    /// Gets or sets ordered structure member types.
    /// </summary>
    [SerializableProperty]
    public ShaderGraphType[] fieldTypes { get; set; } = [];

    /// <summary>
    /// Gets or sets whether the descriptor represents a storage binding.
    /// </summary>
    [SerializableProperty]
    public bool isStorage { get; set; }

    /// <summary>
    /// Gets or sets whether storage is an image instead of a buffer.
    /// </summary>
    [SerializableProperty]
    public bool isImage { get; set; }

    /// <summary>
    /// Gets or sets the complete buffer element type.
    /// </summary>
    [SerializableProperty]
    public ShaderGraphType? storageElement { get; set; }

    /// <summary>
    /// Gets or sets storage access.
    /// </summary>
    [SerializableProperty]
    public RenderStorageAccess access { get; set; }

    /// <summary>
    /// Gets or sets the image texel format.
    /// </summary>
    [SerializableProperty]
    public RenderTextureFormat format { get; set; }

    /// <summary>
    /// Gets or sets the image spatial dimension.
    /// </summary>
    [SerializableProperty]
    public RenderTextureDimension dimension { get; set; } = RenderTextureDimension.Texture2D;

    /// <summary>
    /// Gets or sets whether an image has array layers.
    /// </summary>
    [SerializableProperty]
    public bool isArray { get; set; }

    /// <summary>
    /// Validates and freezes the complete descriptor.
    /// </summary>
    /// <returns>
    /// An immutable type; contradictory or incomplete descriptors fail explicitly.
    /// </returns>
    public ShaderSourceType CreateType()
    {
        if (fieldNames.Length != fieldTypes.Length)
        {
            throw new InvalidOperationException("Shader structure field names and types differ in length.");
        }
        if (isStorage)
        {
            if (element is not null || fieldNames.Length != 0 || length != 0)
            {
                throw new InvalidOperationException("A storage type cannot also be an array or structure.");
            }
            return new ShaderSourceType(
                isImage
                ? new ShaderStorageType(format, access, dimension, isArray)
                : new ShaderStorageType(
                    (storageElement ?? throw new InvalidOperationException("A storage buffer requires its element type.")).CreateType(),
                    access
                )
            );
        }
        if (element is not null)
        {
            if (fieldNames.Length != 0)
            {
                throw new InvalidOperationException("An array cannot also declare structure fields.");
            }
            return new ShaderSourceType(element.CreateType(), length);
        }
        if (length != 0 || storageElement is not null)
        {
            throw new InvalidOperationException("A non-array value contains an unexpected element descriptor.");
        }
        return fieldNames.Length == 0
               ? new ShaderSourceType(id)
               : new ShaderSourceType(
                   id,
                   fieldNames.Select((
                       name,
                       index
                   ) => new ShaderSourceField(name, fieldTypes[index].CreateType())).ToArray()
               );
    }
}
