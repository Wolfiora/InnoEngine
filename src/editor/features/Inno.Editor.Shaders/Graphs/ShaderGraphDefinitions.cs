using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

/// <summary>
/// Owns Shader definition registries and source interpretation independently of documents and presentation.
/// </summary>
/// <remarks>
/// All access uses the workspace owner thread. Borrow registries only during the current Editor generation.
/// Retirement releases their type-catalog leases before the project and plugin generation can be reclaimed.
/// </remarks>
[EditorModule("rendering.shader-definitions", order = 160)]
public sealed class ShaderGraphDefinitions : EditorModule
{
    private const string TEMPLATE_VIEW = "inno.editor.shader.templates";

    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderSourceBundle m_shaderSourceBundle = new();
    private readonly ShaderGraphArtifact m_shaderGraphArtifact = new();
    private readonly ShaderGraphNodes m_shaderGraphNodes = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private AssetPipeline m_assets = default!;
    private SerializationRegistry m_serialization = default!;
    private TypeCatalog m_types = default!;
    private LifetimeScope? m_lifetime;
    private ShaderNodeCompilerRegistry? m_nodes;
    private ShaderSourceFrontendRegistry? m_frontends;
    private ShaderGraphTemplateRegistry? m_templates;
    private ShaderTargetRegistry? m_targets;
    private IEditorInteractionHost? m_interactions;
    private ReadOnlyMemory<byte> m_templateReceipt;
    private long? m_templateVersion;
    private EditorShaderDocuments.Template[] m_isolated = [];
    private bool m_templatesRequested;

    /// <summary>
    /// Gets the borrowed current-generation node compiler registry; access before activation fails.
    /// </summary>
    [ScriptingApiIgnore]
    public ShaderNodeCompilerRegistry nodes => m_nodes ?? throw new InvalidOperationException("Shader definitions have not started.");

    /// <summary>
    /// Gets the borrowed current-generation source frontends; access before activation fails.
    /// </summary>
    [ScriptingApiIgnore]
    public ShaderSourceFrontendRegistry frontends
        => m_frontends ?? throw new InvalidOperationException("Shader definitions have not started.");

    /// <summary>
    /// Gets the borrowed current-generation authoring templates; access before activation fails.
    /// </summary>
    [ScriptingApiIgnore]
    public ShaderGraphTemplateRegistry templates
        => m_templates ?? throw new InvalidOperationException("Shader definitions have not started.");

    /// <summary>
    /// Gets the creation menu for the active built-in and isolated shader template providers.
    /// </summary>
    [ScriptingApiIgnore]
    public IReadOnlyList<ShaderGraphTemplateInfo> availableTemplates
    {
        get
        {
            m_templatesRequested = true;
            IEnumerable<ShaderGraphTemplateInfo> isolated = HasCurrentTemplates()
                                                            ? m_isolated.Select(static item => item.info)
                                                            : [];
            return templates.templates.Concat(isolated)
                .OrderBy(static item => item.displayName, StringComparer.Ordinal)
                .ThenBy(static item => item.id, StringComparer.Ordinal)
                .ToArray();
        }
    }

    /// <summary>
    /// Gets the borrowed current-generation graph targets; access before activation fails.
    /// </summary>
    [ScriptingApiIgnore]
    public ShaderTargetRegistry targets => m_targets ?? throw new InvalidOperationException("Shader definitions have not started.");

    /// <summary>
    /// Gets the current type-catalog revision for invalidating detached interpretation snapshots.
    /// </summary>
    public long typeVersion => m_types.current.version;

    /// <summary>
    /// Describes current node ports using declared source identities and the active compiler generation.
    /// </summary>
    /// <param name="node">
    /// Borrowed neutral node data; neither the node nor its graph is modified or retained.
    /// </param>
    /// <returns>
    /// Ports for this definition. Invalid or unavailable referenced sources throw without changing a document.
    /// </returns>
    public IReadOnlyList<ShaderNodePort> Describe(GraphNodeRecord node)
    {
        ArgumentNullException.ThrowIfNull(node);
        ShaderSourceModuleAnalysis? module = null;
        string implementation = string.Empty;
        ShaderIrStageInput? input = node.definitionID == "inno.shader.stage-input"
            ? m_shaderGraphDocument.Read(node, "settings", new ShaderGraphInputSettings(), m_serialization, context).CreateBinding()
            : null;
        if (node.definitionID == "inno.shader.source")
        {
            Guid id = m_shaderGraphDocument.Read(node, "sourceId", Guid.Empty, m_serialization, context);
            if (id != Guid.Empty
                && m_assets.TryGetInfo(id, out AssetInfo? info)
                && info is not null
                && info.status != AssetImportStatus.Imported
            ) {
                throw new InvalidOperationException("Source function " + info.status + ": " + string.Join("\n", info.diagnostics));
            }
            if (id != Guid.Empty && m_assets.TryLoad(id, out ShaderFunctionAsset? function) && function is not null && !function.isMissing)
            {
                string selected = m_shaderGraphDocument.Read(node, "function", string.Empty, m_serialization, context);
                module = frontends.AnalyzeModule(
                    m_shaderSourceBundle.Decode(m_shaderSourceBundle.Read(function, m_assets), selected, m_serialization)
                );
                implementation = function.implementationId;
            }
        }
        GraphNodeRecord described = node;
        if (node.definitionID == ShaderGraphNodes.CALL_DEFINITION_ID)
        {
            Guid id = m_shaderGraphDocument.Read(node, "sourceId", Guid.Empty, m_serialization, context);
            if (id != Guid.Empty && TryLoadGraphNodeInterface(id, out ShaderGraphNodeInterface? nodeInterface))
            {
                described = new GraphNodeRecord(node.id, node.definitionID) { position = node.position };
                foreach ((string key, GraphSerializedValue value) in node.values)
                {
                    described.SetValue(key, value);
                }
                described.SetValue(
                    ShaderGraphNodes.INTERFACE_KEY,
                    m_shaderGraphDocument.Encode(nodeInterface!, m_serialization, context)
                );
            }
        }
        return nodes.DescribePorts(described, m_serialization, context, module, implementation, input);
    }

    /// <summary>
    /// Reads an imported reusable Shader node interface on the workspace owner thread.
    /// </summary>
    /// <param name="id">
    /// The persistent asset identity in the owning project.
    /// </param>
    /// <returns>
    /// A detached interface. Missing or failed imports throw rather than substituting another source.
    /// </returns>
    public ShaderGraphNodeInterface LoadGraphNodeInterface(Guid id)
        => TryLoadGraphNodeInterface(id, out ShaderGraphNodeInterface? nodeInterface)
           ? nodeInterface!
           : throw new InvalidOperationException("Graph node Shader is unavailable or has import diagnostics.");

    /// <inheritdoc/>
    protected override void OnStart(EditorContext editor)
    {
        AssetPipeline assets = editor.services.Get<AssetPipeline>();
        SerializationRegistry serialization = editor.services.Get<SerializationRegistry>();
        TypeCatalog types = editor.services.Get<TypeCatalog>();
        m_assets = assets;
        m_serialization = serialization;
        m_types = types;
        _ = editor.services.TryGet(out m_interactions);
        var lifetime = new LifetimeScope();
        m_lifetime = lifetime;
        try
        {
            m_nodes = lifetime.Own(new ShaderNodeCompilerRegistry(m_types));
            m_frontends = lifetime.Own(new ShaderSourceFrontendRegistry(m_types));
            m_templates = lifetime.Own(new ShaderGraphTemplateRegistry(m_types));
            m_targets = lifetime.Own(new ShaderTargetRegistry(m_types));
        }
        catch (Exception failure)
        {
            try
            {
                lifetime.Dispose();
            }
            catch (Exception retirement)
            {
                throw new AggregateException(failure, retirement);
            }
            throw;
        }
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext editor)
    {
        if (m_interactions?.TryGetModule(out IEditorDocumentRenderer? documents) != true || documents is null)
        {
            return;
        }
        if (!documents.hasViewports && !m_templatesRequested)
        {
            documents.Release(TEMPLATE_VIEW);
            return;
        }
        (ReadOnlyMemory<byte> result, _, string? error) = documents.RenderAsset(
            TEMPLATE_VIEW,
            (1, 1),
            EditorShaderDocuments.templateRequest,
            includeAuthoringInputs: true
        );
        if (!result.IsEmpty || error is not null)
        {
            m_templatesRequested = false;
        }
        if (result.Equals(m_templateReceipt))
        {
            return;
        }
        m_templateReceipt = result;
        m_templateVersion = result.IsEmpty ? null : documents.authoringVersion;
        if (result.IsEmpty)
        {
            m_isolated = [];
            return;
        }
        HashSet<string> local = templates.templates.Select(static item => item.id).ToHashSet(StringComparer.Ordinal);
        m_isolated = (JsonSerializer.Deserialize<EditorShaderDocuments.Template[]>(result.Span) ?? [])
            .Where(item => !local.Contains(item.info.id))
            .ToArray();
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext editor)
    {
        m_templatesRequested = false;
        m_isolated = [];
        m_templateReceipt = default;
        m_templateVersion = null;
        m_interactions = null;
        m_lifetime?.Dispose();
        m_lifetime = null;
        m_nodes = null;
        m_frontends = null;
        m_templates = null;
        m_targets = null;
    }

    internal byte[] CreateTemplate(string id)
    {
        if (m_isolated.SingleOrDefault(item => item.info.id == id) is { } provider)
        {
            // The menu may have been open across a generation change. Consume only its current receipt.
            if (!HasCurrentTemplates())
            {
                throw new InvalidOperationException("The Shader template changed during creation.");
            }
            if (provider.error is not null)
            {
                throw new InvalidOperationException(provider.error);
            }
            return provider.source.ToArray();
        }
        GraphDocument graph = templates.Create(id, m_serialization, context);
        return new GraphDocumentCodec().Encode(graph, m_serialization);
    }

    private SerializationContext context => m_assetSerializationContext.Create(m_assets);

    private bool HasCurrentTemplates()
        => m_templateVersion is { } version
           && m_interactions?.TryGetModule(out IEditorDocumentRenderer? documents) == true
           && documents?.authoringVersion == version;

    private bool TryLoadGraphNodeInterface(
        Guid id,
        out ShaderGraphNodeInterface? nodeInterface
    ) {
        nodeInterface = null;
        if (!m_assets.TryGetInfo(id, out AssetInfo? info) || info is null || info.status != AssetImportStatus.Imported
            || !m_assets.TryLoad(id, out ShaderAsset? shader) || shader is null || shader.isMissing
        ) {
            return false;
        }
        GraphDocument graph = m_shaderGraphArtifact.ReadDocument(m_shaderGraphArtifact.Read(shader, m_assets), m_serialization);
        nodeInterface = m_shaderGraphNodes.ReadInterface(graph, m_serialization, context);
        return true;
    }
}
