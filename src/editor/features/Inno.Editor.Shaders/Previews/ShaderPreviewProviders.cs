using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Renders isolated Shader previews using the active generation's rendering contracts.
/// </summary>
[EditorModule("rendering.shader-preview-providers", order = 175)]
public sealed class ShaderPreviewProviders : EditorModule
{
    private const string MISSING_PROVIDER = "No preview provider for this Shader contract.";

    private readonly ShaderGraphDocument m_shaderGraphDocument = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private TypeCatalog m_types = default!;
    private Registry m_registry = default!;
    private AssetPipeline m_assets = default!;
    private SerializationRegistry m_serialization = default!;
    private IEditorInteractionHost? m_interactions;

    /// <summary>
    /// Captures a standalone raster draft with an Editor-local preview technique when the graph has no authored techniques.
    /// </summary>
    /// <param name="graph">
    /// The detached Shader Graph to compile.
    /// </param>
    /// <returns>
    /// The graph for preview compilation. The supplied graph and its source asset are never modified.
    /// </returns>
    public GraphDocument PrepareDraft(GraphDocument graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        SerializationContext context = m_assetSerializationContext.Create(m_assets);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context);
        if (definition.techniques.Length != 0
            || definition.passes is not [var pass]
            || pass.programKind != ShaderProgramKind.Raster
            || pass.renderState.topology != RenderPrimitiveTopology.TriangleList
        ) {
            return graph;
        }

        definition.techniques = [new ShaderTechniqueDefinition(
            new ShaderTechniqueID("editor-preview"),
            new ShaderContractID(ShaderGraphRasterPreview.CONTRACT),
            [new ShaderTechniquePass(ShaderGraphRasterPreview.ROLE, pass.name)]
        )];
        GraphDocument candidate = graph.Clone();
        candidate.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition, context), m_serialization, context)
        );
        return candidate;
    }

    /// <summary>
    /// Submits the preview for the unambiguous contract selected by the current material.
    /// </summary>
    /// <param name="context">
    /// Isolated preview inputs for the current frame.
    /// </param>
    /// <param name="previews">
    /// The rendering host that owns the preview target.
    /// </param>
    /// <param name="handle">
    /// Receives a borrow of the current frame's preview when the output is ready.
    /// </param>
    /// <param name="unavailableReason">
    /// Receives the reason a preview cannot be selected, or null while its output warms up.
    /// </param>
    /// <returns>
    /// True when the isolated preview output is ready to draw.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The preview context or rendering host is null.
    /// </exception>
    public bool TryRender(
        ShaderPreviewContext context,
        IEditorPreviewService previews,
        out EditorPreviewHandle handle,
        out string? unavailableReason
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(previews);
        using IDisposable operation = m_types.AcquireOperation("Build isolated Shader preview");
        handle = default;
        if (!TryResolve(m_registry.providers, context, out ShaderPreviewProvider? provider, out unavailableReason))
        {
            if (unavailableReason == MISSING_PROVIDER
                && m_interactions?.TryGetModule(out IEditorDocumentRenderer? documents) == true && documents is not null
            ) {
                (_, EditorViewportComposition? image, string? error) = documents.RenderAsset(
                    context.resourceID.value,
                    (context.pixelWidth, context.pixelHeight),
                    EditorShaderDocuments.Capture(context, m_serialization, m_assetSerializationContext.Create(m_assets))
                );
                unavailableReason = error;
                return image is not null && previews.TryRender(image, out handle);
            }
            return false;
        }
        EditorViewportLayer layer = provider.CreateLayer(context);
        return previews.TryRender(
            new EditorViewportComposition(
                context.resourceID.value,
                context.pixelWidth,
                context.pixelHeight,
                RenderTextureFormat.RGBA8,
                [layer]
            ),
            out handle
        );
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => m_registry.Dispose();

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        TypeCatalog types = context.services.Get<TypeCatalog>();
        AssetPipeline assets = context.services.Get<AssetPipeline>();
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        m_types = types;
        m_registry = new Registry(types);
        m_assets = assets;
        m_serialization = serialization;
        _ = context.services.TryGet(out m_interactions);
    }

    internal static bool TryResolve(
        IReadOnlyDictionary<string, ShaderPreviewProvider> providers,
        ShaderPreviewContext context,
        [NotNullWhen(true)] out ShaderPreviewProvider? provider,
        out string? unavailableReason
    ) {
        ShaderTechniqueID selected = context.material.techniqueId;
        provider = null;
        string? contract = null;
        foreach (ShaderTechniqueDefinition technique in context.definition.techniques)
        {
            string id = technique.contract.value;
            if (selected.isValid && technique.id != selected
                || id == contract
                || !providers.TryGetValue(id, out ShaderPreviewProvider? match)
            ) {
                continue;
            }
            if (provider is not null)
            {
                provider = null;
                unavailableReason = "Select a Technique to choose an unambiguous preview contract.";
                return false;
            }
            contract = id;
            provider = match;
        }
        if (provider is null)
        {
            unavailableReason = MISSING_PROVIDER;
            return false;
        }
        unavailableReason = null;
        return true;
    }

    internal sealed class Registry(TypeCatalog types) : TypeRegistry<IReadOnlyDictionary<string, ShaderPreviewProvider>>(types)
    {
        internal IReadOnlyDictionary<string, ShaderPreviewProvider> providers => current;

        /// <inheritdoc/>
        protected override IReadOnlyDictionary<string, ShaderPreviewProvider> Build(TypeCacheSnapshot snapshot)
        {
            var result = new Dictionary<string, ShaderPreviewProvider>(StringComparer.Ordinal);
            try
            {
                foreach (TypeRef reference in snapshot.GetTypesWithAttribute<ShaderPreviewProviderAttribute>())
                {
                    Type type = reference.Resolve(snapshot);
                    string id = type.GetCustomAttribute<ShaderPreviewProviderAttribute>()!.contractID;
                    if (result.ContainsKey(id))
                    {
                        throw new InvalidOperationException("Duplicate Shader preview contract: " + id);
                    }
                    result.Add(id, CreateExtension<ShaderPreviewProvider>(type));
                }
                return result;
            }
            catch (Exception failure)
            {
                try
                {
                    DisposeExtensions(result.Values);
                }
                catch (Exception retirement)
                {
                    throw new AggregateException(failure, retirement);
                }
                throw;
            }
        }

        /// <inheritdoc/>
        protected override void DisposeSnapshot(IReadOnlyDictionary<string, ShaderPreviewProvider> snapshot)
            => DisposeExtensions(snapshot.Values);
    }
}
