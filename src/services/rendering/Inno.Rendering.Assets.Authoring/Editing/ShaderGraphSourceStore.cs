using System;
using System.IO;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Rendering.Assets.Authoring;

/// <summary>
/// Reads and atomically saves the sole shader graph source format without requiring successful compilation.
/// </summary>
[StableTypeID("dcfd81b7-a22d-5b35-a79a-a608e69b7ad8")]
public sealed class ShaderGraphSourceStore
{
    private readonly GraphDocumentCodec m_graphCodec = new();
    private readonly AssetSourceStore m_sources;
    private readonly SerializationRegistry m_serialization;

    /// <summary>
    /// Uses the authoritative asset mounts and native graph serializer.
    /// </summary>
    /// <param name="assets">
    /// Owner-thread authoring asset pipeline.
    /// </param>
    /// <param name="serialization">
    /// Current native converter registry.
    /// </param>
    public ShaderGraphSourceStore(
        AssetPipeline assets,
        SerializationRegistry serialization
    ) {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(serialization);
        m_sources = assets.CreateSourceStore();
        m_serialization = serialization;
    }

    /// <summary>
    /// Reads source directly, so a broken graph remains editable even when import has no successful artifact.
    /// </summary>
    /// <param name="path">
    /// Exact graph path within an active asset mount.
    /// </param>
    /// <returns>
    /// A detached native source snapshot with its conflict-detection fingerprint.
    /// </returns>
    public ShaderGraphSourceSnapshot Read(AssetPath path)
    {
        Validate(path);
        AssetSourceSnapshot source = m_sources.Read(path);
        return new(m_graphCodec.Decode(source.bytes, m_serialization), source.contentHash, source.isReadOnly);
    }

    /// <summary>
    /// Saves serializable graph records independently of import or native compilation success.
    /// </summary>
    /// <param name="path">
    /// Exact destination within a writable active mount.
    /// </param>
    /// <param name="graph">
    /// Complete graph, including missing nodes and unresolved ports.
    /// </param>
    /// <param name="expectedHash">
    /// Fingerprint from the last read/save; null requires a new, nonexistent file.
    /// </param>
    /// <returns>
    /// The saved fingerprint. Import runs separately through the normal asset watcher.
    /// </returns>
    /// <exception cref="IOException">
    /// The source changed externally, disappeared, or could not be written.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The mount is unavailable or read-only.
    /// </exception>
    public string Save(
        AssetPath path,
        GraphDocument graph,
        string? expectedHash
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        Validate(path);
        return m_sources.Save(path, m_graphCodec.Encode(graph, m_serialization), expectedHash);
    }

    private static void Validate(AssetPath path)
    {
        if (!path.isValid || !path.localPath.EndsWith(".ishader", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A shader graph source must use the .ishader extension.", nameof(path));
        }
    }
}
