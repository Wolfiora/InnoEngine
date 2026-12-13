using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

namespace Inno.Rendering.Assets.Authoring;

[AssetImporter("inno.rendering.shader")]
[StableTypeID("8e87052c-6ea6-52d3-9201-8544c4f75013")]
internal sealed class ShaderAssetImporter : AssetImporter<ShaderAsset>
{
    private readonly ShaderGraphArtifact m_shaderGraphArtifact = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly GraphDocumentCodec m_graphCodec = new();

    /// <summary>
    /// Gets the normalized source extensions accepted by this importer.
    /// </summary>
    public override IReadOnlyList<string> supportedExtensions { get; } = [".ishader"];

    /// <summary>
    /// Imports source content into a validated runtime asset and artifact set.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="output">
    /// The import output writer that receives runtime data and dependency declarations.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels the operation before it commits.
    /// </param>
    /// <returns>
    /// An asynchronous operation that completes after all requested work has finished.
    /// </returns>
    protected override async ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<ShaderAsset> output,
        CancellationToken cancellationToken
    ) {
        GraphDocument graph = m_graphCodec.Decode(context.sourceBytes.Span, context.serialization);
        var dependencies = new AssetDependencyCollection();
        SerializationContext owner = m_assetSerializationContext.Create(context.references, dependencies);
        byte[] captured;
        try
        {
            captured = m_shaderGraphArtifact.Capture(
                graph,
                context.types,
                context.serialization,
                owner,
                (
                    id,
                    path
                ) =>
                {
                    context.DependsOnArtifact(id);
                    AssetObject resolved = context.references.Resolve(
                        id,
                        context.services.GetStableTypeID<ShaderFunctionAsset>(),
                        path,
                        typeof(ShaderFunctionAsset),
                        $"shader.sources[{id}]"
                    );
                    if (resolved is not ShaderFunctionAsset { isMissing: false } source)
                    {
                        throw new InvalidDataException($"Shader function '{id}' is unavailable. Its graph reference is preserved.");
                    }
                    using ArtifactLease sourceLease = context.AcquireArtifact(
                        source.identity.persistentID,
                        ShaderSourceBundle.OUTPUT_NAME
                    );
                    return sourceLease.ReadAllBytes();
                },
                (
                    id,
                    path
                ) =>
                {
                    context.DependsOnArtifact(id);
                    AssetObject resolved = context.references.Resolve(
                        id,
                        context.services.GetStableTypeID<ShaderAsset>(),
                        path,
                        typeof(ShaderAsset),
                        $"shader.graphNodes[{id}]"
                    );
                    if (resolved is not ShaderAsset { isMissing: false } node)
                    {
                        throw new InvalidDataException($"Shader graph node '{id}' is unavailable. Its graph reference is preserved.");
                    }
                    using ArtifactLease graphLease = context.AcquireArtifact(node.identity.persistentID, ShaderGraphArtifact.OUTPUT_NAME);
                    return m_shaderGraphArtifact.ReadDocument(graphLease.ReadAllBytes(), context.serialization);
                },
                cancellationToken
            );
        }
        catch (ShaderTargetUnavailableException exception)
        {
            throw new AssetImportExtensionUnavailableException("inno.rendering.shader-target", exception.targetID);
        }
        ShaderDefinition definition = m_shaderGraphArtifact.ReadDefinition(captured, context.serialization, owner);
        // Function dependencies are authoring-only; texture defaults remain ordinary runtime references.
        _ = context.serialization.Serialize(definition, owner);
        foreach (AssetDependency dependency in dependencies.dependencies)
        {
            output.DependsOnAsset(dependency);
        }
        var asset = new ShaderAsset();
        asset.SetDefinition(definition, context.serialization, owner);
        output.SetAsset(asset);
        if (definition.passes.Length == 0)
        {
            output.SetDeploymentScope(AssetDeploymentScope.AuthoringOnly);
        }
        else
        {
            await output.WriteArtifactAsync(
                "runtime",
                ReadOnlyMemory<byte>.Empty,
                cancellationToken: cancellationToken
            ).ConfigureAwait(false);
        }
        await output.WriteArtifactAsync(
            ShaderGraphArtifact.OUTPUT_NAME,
            captured,
            AssetDeploymentScope.AuthoringOnly,
            cancellationToken
        ).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a validated asset representation to its writable source mount.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="asset">
    /// The validated asset instance exported by this operation.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels the operation before it commits.
    /// </param>
    /// <returns>
    /// An asynchronous operation that completes after all requested work has finished.
    /// </returns>
    protected override ValueTask<ReadOnlyMemory<byte>?> ExportAsync(
        AssetExportContext context,
        ShaderAsset asset,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<ReadOnlyMemory<byte>?>(
            m_graphCodec.Encode(
                m_shaderGraphArtifact.ReadDocument(
                    m_shaderGraphArtifact.Read(asset, context.artifacts),
                    context.serialization
                ),
                context.serialization
            )
        );
    }
}
