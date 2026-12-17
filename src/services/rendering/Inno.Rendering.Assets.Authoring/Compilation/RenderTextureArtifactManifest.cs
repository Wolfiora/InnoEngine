using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Inno.Assets;
using Inno.Rendering.Assets;
using Inno.Scripting.Api;

namespace Inno.Rendering.Assets.Authoring;

/// <summary>
/// Freezes the texture slots of a baked asset for a compiler that cannot load its implementation type.
/// </summary>
public sealed class RenderTextureArtifactManifest
{
    /// <summary>
    /// Identifies the slot declarations in the same artifact bundle as their encoded images.
    /// </summary>
    public const string OUTPUT_NAME = "render-texture-slots";

    private const int BYTE_LIMIT = 1024 * 1024;
    private readonly Slot[] m_slots;

    /// <summary>
    /// Captures the current slot declarations without retaining a reference to the asset.
    /// </summary>
    /// <param name="source">
    /// The asset after its baker has finalized its texture slots.
    /// </param>
    public RenderTextureArtifactManifest(IRenderTextureArtifactSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        m_slots = source.textureArtifacts.Select(static slot => new Slot(slot.id, slot.sourceOutputName, slot.colorSpace)).ToArray();
    }

    /// <summary>
    /// Adds the manifest after the baker has produced the named image outputs.
    /// </summary>
    /// <param name="outputs">
    /// The current import's uncommitted outputs, indexed by exact artifact name.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// A slot is invalid, has no image, or the descriptor exceeds the transfer budget.
    /// </exception>
    public void Write(IDictionary<string, byte[]> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        foreach (Slot slot in m_slots)
        {
            if (string.IsNullOrWhiteSpace(slot.id) || string.IsNullOrWhiteSpace(slot.output)
                || !Enum.IsDefined(slot.colorSpace) || !outputs.ContainsKey(slot.output)
            ) {
                throw new InvalidDataException($"Texture slot '{slot.id}' has no valid image output.");
            }
        }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(m_slots);
        if (bytes.Length > BYTE_LIMIT)
        {
            throw new InvalidDataException("The baked texture slot manifest is too large.");
        }
        outputs.Add(OUTPUT_NAME, bytes);
    }

    /// <summary>
    /// Reads one verified bundle's detached slot declarations for target compilation.
    /// </summary>
    /// <param name="artifacts">
    /// The authoring generation that owns both the manifest and the images.
    /// </param>
    /// <param name="assetID">
    /// Persistent identity of the baked asset.
    /// </param>
    /// <returns>
    /// Asset-local texture declarations in the original order.
    /// </returns>
    [ScriptingApiIgnore]
    public static IReadOnlyList<RenderTextureArtifactSlot> Read(
        IAssetArtifactLookup artifacts,
        Guid assetID
    ) {
        ArgumentNullException.ThrowIfNull(artifacts);
        using ArtifactLease lease = artifacts.AcquireArtifact(assetID, OUTPUT_NAME);
        if (lease.info.length > BYTE_LIMIT)
        {
            throw new InvalidDataException("The baked texture slot manifest is too large.");
        }
        Slot[] slots = JsonSerializer.Deserialize<Slot[]>(lease.ReadAllBytes())
                       ?? throw new InvalidDataException("Missing baked texture slots.");
        return slots.Select(static slot => new RenderTextureArtifactSlot(slot.id, slot.output, slot.colorSpace)).ToArray();
    }

    private readonly record struct Slot(
        string id,
        string output,
        TextureColorSpace colorSpace
    );
}
