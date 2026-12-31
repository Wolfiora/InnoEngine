using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Inno.Core.Diagnostics;
using Inno.Core.Serialization;
using Inno.Editor.Rendering;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Resolves template factories and preview providers in the generation that owns the shader extensions.
/// </summary>
public sealed class EditorShaderDocuments
{
    /// <summary>
    /// Creates the requested isolated preview layer or supplies detached shader template sources.
    /// </summary>
    /// <param name="document">
    /// The input request. On return the asset payload contains the result metadata.
    /// </param>
    /// <param name="types">
    /// Current worker catalog.
    /// </param>
    /// <param name="serialization">
    /// Current generation converters.
    /// </param>
    /// <param name="references">
    /// Asset references owned by this document operation.
    /// </param>
    /// <param name="diagnostics">
    /// Reporter for this isolated preview.
    /// </param>
    /// <param name="size">
    /// Physical target dimensions.
    /// </param>
    /// <returns>
    /// An isolated layer, or null for template-only requests.
    /// </returns>
    public EditorViewportLayer? Prepare(
        EditorDocumentView document,
        TypeCatalog types,
        SerializationRegistry serialization,
        SerializationContext references,
        IDiagnosticReporter diagnostics,
        (int width, int height) size
    ) {
        ArgumentNullException.ThrowIfNull(document);
        if (document.asset.Span.SequenceEqual(templateRequest.Span))
        {
            using var templates = new ShaderGraphTemplateRegistry(types);
            List<Template> results = [];
            var codec = new GraphDocumentCodec();
            foreach (ShaderGraphTemplateInfo info in templates.templates)
            {
                try
                {
                    byte[] source = codec.Encode(templates.Create(info.id, serialization, references), serialization);
                    results.Add(new Template(info, source, null));
                }
                catch (Exception failure)
                {
                    results.Add(new Template(info, [], failure.Message));
                }
            }
            document.asset = JsonSerializer.SerializeToUtf8Bytes(results);
            return null;
        }
        Candidate candidate = JsonSerializer.Deserialize<Candidate>(document.asset.Span)
                              ?? throw new InvalidDataException("Missing Shader preview candidate.");
        document.asset = default;
        RenderShaderArtifact artifact = new RenderShaderArtifactCodec().Decode(
            candidate.artifact,
            candidate.name,
            RenderShaderVariant.Parse(candidate.variant)
        );
        var context = new ShaderPreviewContext(
            new RenderPersistentResourceID(candidate.resource),
            serialization.Deserialize<MaterialAsset>(candidate.material, references),
            artifact,
            serialization.Deserialize<ShaderDefinition>(artifact.definitionData.Span, references),
            diagnostics,
            size.width,
            size.height
        );
        using var providers = new ShaderPreviewProviders.Registry(types);
        if (!ShaderPreviewProviders.TryResolve(providers.providers, context, out ShaderPreviewProvider? provider, out string? reason))
        {
            throw new InvalidOperationException(reason);
        }
        return provider.CreateLayer(context);
    }

    internal static ReadOnlyMemory<byte> templateRequest => "templates"u8.ToArray();

    internal static byte[] Capture(
        ShaderPreviewContext context,
        SerializationRegistry serialization,
        SerializationContext references
    ) => JsonSerializer.SerializeToUtf8Bytes(
        new Candidate(
            context.resourceID.value,
            context.artifact.shaderName,
            context.artifact.variant.value,
            new RenderShaderArtifactCodec().Encode(context.artifact),
            serialization.Serialize(context.material, references)
        )
    );

    internal sealed record Template(
        ShaderGraphTemplateInfo info,
        byte[] source,
        string? error
    );

    private sealed record Candidate(
        string resource,
        string name,
        string variant,
        byte[] artifact,
        byte[] material
    );
}
