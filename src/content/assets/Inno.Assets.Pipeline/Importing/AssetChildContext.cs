using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Serialization;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Provides read-only inputs for one contribution to a primary import.
/// </summary>
public sealed class AssetChildContext
{
    private readonly IReadOnlyDictionary<string, ReadOnlyMemory<byte>> m_outputs;

    internal AssetChildContext(
        AssetImportContext source,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> outputs,
        ISerializable? settings
    ) {
        this.source = source;
        m_outputs = outputs;
        this.settings = settings;
    }

    /// <summary>
    /// Gets the current source snapshot and its controlled dependency services.
    /// </summary>
    public AssetImportContext source { get; }

    /// <summary>
    /// Gets this contributor's detached settings, if it declares a settings type.
    /// </summary>
    public ISerializable? settings { get; }

    /// <summary>
    /// Gets the primary import's staged output without loading a committed primary asset.
    /// </summary>
    /// <param name="name">
    /// The primary output name.
    /// </param>
    /// <returns>
    /// The output bytes, or null if the importer did not publish that name.
    /// </returns>
    public ReadOnlyMemory<byte>? ReadPrimaryOutput(string name)
        => m_outputs.TryGetValue(name, out ReadOnlyMemory<byte> bytes) ? bytes : null;
}
