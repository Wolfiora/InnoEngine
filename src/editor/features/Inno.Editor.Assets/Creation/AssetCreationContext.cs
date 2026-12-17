using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Scripting.Api;

namespace Inno.Editor.Assets;

/// <summary>
/// Provides source encoding services to one detached Asset creation template invocation.
/// </summary>
public sealed class AssetCreationContext
{
    private readonly NativeAssetSourceSerialization m_codec = new();

    /// <summary>
    /// Creates a context over the source serializer owned by the active Asset pipeline.
    /// </summary>
    /// <param name="services">
    /// Source serializer carrying the active reference context.
    /// </param>
    [ScriptingApiIgnore]
    public AssetCreationContext(AssetSerializationServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        this.services = services;
    }

    /// <summary>
    /// Gets the serializer for defaults and embedded settings captured by this template.
    /// </summary>
    public AssetSerializationServices services { get; }

    /// <summary>
    /// Encodes an Asset value through the current native structured source serializer.
    /// </summary>
    /// <param name="asset">
    /// Detached Asset value to encode.
    /// </param>
    /// <returns>
    /// Complete native source bytes, including the concrete serialized type identity.
    /// </returns>
    public byte[] EncodeNative(AssetObject asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return m_codec.Export(asset, services);
    }
}
