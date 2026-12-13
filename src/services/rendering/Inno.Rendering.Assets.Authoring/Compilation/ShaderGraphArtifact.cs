using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Inno.Assets;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

namespace Inno.Rendering.Assets.Authoring;

/// <summary>
/// Persists graph and frozen function inputs as an authoring artifact; Player export removes this payload.
/// </summary>
[StableTypeID("1bb0d88f-b8ca-5d43-a91c-8d6d4ac0f0c2")]
public sealed partial class ShaderGraphArtifact
{
    /// <summary>
    /// Identifies the authoring-only graph and frozen source output.
    /// </summary>
    public const string OUTPUT_NAME = "shader-graph";

    private readonly ShaderGraphNodes m_shaderGraphNodes = new();
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderSourceBundle m_shaderSourceBundle = new();

    /// <summary>
    /// Freezes an authored graph and its target-expanded function dependencies without publishing an asset.
    /// </summary>
    /// <param name="graph">
    /// Detached authoring document, including incomplete source records.
    /// </param>
    /// <param name="types">
    /// Current leased authoring generation.
    /// </param>
    /// <param name="serialization">
    /// Owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner reference and dependency context.
    /// </param>
    /// <param name="readSource">
    /// Reads an immutable function bundle by stable identity and diagnostic last-known path.
    /// </param>
    /// <param name="readGraph">
    /// Reads an authored Shader graph used as a reusable node, when the graph contains one.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation before node expansion, target expansion and dependency reads.
    /// </param>
    /// <returns>
    /// Native immutable authoring artifact bytes usable by import or isolated preview compilation.
    /// </returns>
    public byte[] Capture(
        GraphDocument graph,
        TypeCatalog types,
        SerializationRegistry serialization,
        SerializationContext context,
        Func<Guid, string, byte[]> readSource,
        Func<Guid, string, GraphDocument>? readGraph = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(readSource);
        using IDisposable operation = types.AcquireOperation("Capture shader authoring candidate");
        using var targets = new ShaderTargetRegistry(types);
        GraphDocument expanded = m_shaderGraphNodes.Expand(graph, readGraph ?? MissingGraphResolver, serialization, context);
        GraphDocument program = targets.Expand(expanded, serialization, context, cancellationToken);
        var sources = new Dictionary<GraphNodeID, byte[]>();
        foreach (GraphNodeRecord node in program.nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.definitionID != "inno.shader.source")
            {
                continue;
            }
            Guid id = m_shaderGraphDocument.Read(node, "sourceId", Guid.Empty, serialization, context);
            if (id == Guid.Empty)
            {
                continue;
            }
            string path = m_shaderGraphDocument.Read(node, "sourcePath", string.Empty, serialization, context);
            sources.Add(node.id, readSource(id, path));
        }
        return Encode(graph, sources, serialization, program);
    }

    /// <summary>
    /// Reads the target-expanded runtime interface from the same frozen candidate as its computations.
    /// </summary>
    /// <param name="bytes">
    /// Immutable captured authoring artifact.
    /// </param>
    /// <param name="serialization">
    /// Owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner asset references.
    /// </param>
    /// <returns>
    /// Detached definition paired with these exact graph programs.
    /// </returns>
    public ShaderDefinition ReadDefinition(
        ReadOnlySpan<byte> bytes,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        var graphCodec = new GraphDocumentCodec();
        return m_shaderGraphDocument.ReadDefinition(
            graphCodec.Decode(serialization.Deserialize<ArtifactData>(bytes).program, serialization),
            serialization,
            context
        );
    }

    /// <summary>
    /// Reads a retained immutable authoring snapshot through its explicit artifact owner.
    /// </summary>
    /// <param name="shader">
    /// Stable Shader asset identity.
    /// </param>
    /// <param name="artifacts">
    /// Current authoring artifact lookup.
    /// </param>
    /// <returns>
    /// Detached graph bytes; absent authoring data is an error, never a runtime fallback.
    /// </returns>
    public byte[] Read(
        ShaderAsset shader,
        IAssetArtifactLookup artifacts
    ) {
        ArgumentNullException.ThrowIfNull(shader);
        ArgumentNullException.ThrowIfNull(artifacts);
        using ArtifactLease lease = artifacts.AcquireArtifact(shader.identity.persistentID, OUTPUT_NAME);
        return lease.ReadAllBytes();
    }

    /// <summary>
    /// Fingerprints semantic graph records and every frozen source dependency, excluding node positions and reserved Editor metadata.
    /// </summary>
    /// <param name="bytes">
    /// Committed graph authoring artifact.
    /// </param>
    /// <param name="serialization">
    /// Owner native converter registry.
    /// </param>
    /// <returns>
    /// A stable semantic identity; target, variant and extension generation remain separate compiler cache inputs.
    /// </returns>
    public string GetSemanticHash(
        ReadOnlySpan<byte> bytes,
        SerializationRegistry serialization
    ) {
        var graphCodec = new GraphDocumentCodec();
        ArtifactData data = serialization.Deserialize<ArtifactData>(bytes);
        GraphDocument graph = graphCodec.Decode(data.program, serialization);
        foreach (GraphNodeRecord node in graph.nodes)
        {
            node.position = default;
            foreach (string key in node.values.Keys.Where(static key => key.StartsWith("inno.editor.", StringComparison.Ordinal)).ToArray())
            {
                node.RemoveValue(key);
            }
        }
        foreach (string key in graph.metadata.Keys.Where(static key => key.StartsWith("inno.editor.", StringComparison.Ordinal)).ToArray())
        {
            graph.RemoveMetadata(key);
        }
        data.document = [];
        data.program = graphCodec.Encode(graph, serialization);
        return Convert.ToHexString(SHA256.HashData(serialization.Serialize(data)));
    }

    /// <summary>
    /// Captures one native immutable graph import candidate.
    /// </summary>
    /// <param name="graph">
    /// Authored graph with original node and port identities.
    /// </param>
    /// <param name="sources">
    /// Frozen function bundles keyed by source node identity.
    /// </param>
    /// <param name="serialization">
    /// Owner native converter registry.
    /// </param>
    /// <param name="program">
    /// Target-expanded explicit stages, or null when the authored graph already contains them.
    /// </param>
    /// <returns>
    /// Deterministic authoring artifact bytes without live objects.
    /// </returns>
    public byte[] Encode(
        GraphDocument graph,
        IReadOnlyDictionary<GraphNodeID, byte[]> sources,
        SerializationRegistry serialization,
        GraphDocument? program = null
    ) {
        var graphCodec = new GraphDocumentCodec();
        return serialization.Serialize(new ArtifactData
        {
            document = graphCodec.Encode(graph, serialization),
            program = graphCodec.Encode(program ?? graph, serialization),
            sources = sources.OrderBy(static pair => pair.Key.value, StringComparer.Ordinal)
                .Select(static pair => new SourceData { node = pair.Key.value, bundle = pair.Value.ToArray() })
                .ToArray()
        });
    }

    /// <summary>
    /// Restores the imported graph for authoring or source export.
    /// </summary>
    /// <param name="bytes">
    /// Current authoring artifact bytes.
    /// </param>
    /// <param name="serialization">
    /// Owner native converter registry.
    /// </param>
    /// <returns>
    /// A detached graph retaining all authored records.
    /// </returns>
    public GraphDocument ReadDocument(
        ReadOnlySpan<byte> bytes,
        SerializationRegistry serialization
    ) {
        var graphCodec = new GraphDocumentCodec();
        return graphCodec.Decode(serialization.Deserialize<ArtifactData>(bytes).document, serialization);
    }

    /// <summary>
    /// Analyzes frozen functions and lowers the graph in the owner's active generation.
    /// </summary>
    /// <param name="bytes">
    /// Committed authoring artifact bytes.
    /// </param>
    /// <param name="implementationID">
    /// Selected adapter implementation identity.
    /// </param>
    /// <param name="nodes">
    /// Shared node compiler registry.
    /// </param>
    /// <param name="frontends">
    /// Shared language frontend registry.
    /// </param>
    /// <param name="serialization">
    /// Owner native converter registry.
    /// </param>
    /// <param name="context">
    /// Complete owner asset/reference context.
    /// </param>
    /// <param name="defines">
    /// Exact target/variant preprocessing inputs.
    /// </param>
    /// <returns>
    /// Complete typed stages or graph diagnostics, never a partial candidate.
    /// </returns>
    public ShaderGraphProgramResult Lower(
        ReadOnlySpan<byte> bytes,
        string implementationID,
        ShaderNodeCompilerRegistry nodes,
        ShaderSourceFrontendRegistry frontends,
        SerializationRegistry serialization,
        SerializationContext context,
        IReadOnlyDictionary<string, string>? defines = null
    ) {
        var graphCodec = new GraphDocumentCodec();
        ArtifactData data = serialization.Deserialize<ArtifactData>(bytes);
        GraphDocument graph = graphCodec.Decode(data.program, serialization);
        Dictionary<GraphNodeID, ShaderSourceModuleAnalysis> sources = data.sources.ToDictionary(
            static source => new GraphNodeID(source.node),
            source =>
            {
                GraphNodeRecord node = graph.FindNode(new GraphNodeID(source.node))
                                       ?? throw new InvalidOperationException($"Captured source node '{source.node}' is unavailable.");
                string function = m_shaderGraphDocument.Read(node, "function", string.Empty, serialization, context);
                if (string.IsNullOrWhiteSpace(function))
                {
                    throw new InvalidOperationException($"Source node '{source.node}' has no exported function selection.");
                }
                return frontends.AnalyzeModule(m_shaderSourceBundle.Decode(source.bundle, function, serialization, defines));
            }
        );
        return new ShaderGraphProgramCompiler(nodes).Lower(graph, implementationID, sources, serialization, context);
    }

    private static GraphDocument MissingGraphResolver(
        Guid id,
        string path
    ) => throw new InvalidOperationException(
        $"Shader graph node '{id}' at '{path}' requires a graph resolver during artifact capture."
    );

    [StableTypeID("16182a41-f19b-5a28-a66f-5310360f8a32")]
    private sealed class ArtifactData : ISerializable
    {
        /// <summary>
        /// Gets or sets native graph bytes.
        /// </summary>
        [SerializableProperty]
        public byte[] document { get; set; } = [];

        /// <summary>
        /// Gets or sets explicit target-expanded stage graph bytes.
        /// </summary>
        [SerializableProperty]
        public byte[] program { get; set; } = [];

        /// <summary>
        /// Gets or sets frozen functions by node identity.
        /// </summary>
        [SerializableProperty]
        public SourceData[] sources { get; set; } = [];
    }

    [StableTypeID("91d54277-1257-5bf0-904d-165e8092fe4a")]
    private struct SourceData
    {
        /// <summary>
        /// Gets or sets the stable source node identity.
        /// </summary>
        public string node { get; set; }

        /// <summary>
        /// Gets or sets native frozen function bytes.
        /// </summary>
        public byte[] bundle { get; set; }
    }
}
