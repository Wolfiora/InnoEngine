using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Owns revision-bound shader checks and their optional preview surfaces on the editor thread.
/// </summary>
[EditorModule("shader.checks")]
public sealed class ShaderChecks : EditorModule
{
    private readonly Dictionary<Guid, Check> m_checks = [];
    private EditorShaderCompilation? m_compiler;
    private ShaderPreviewProviders m_providers = null!;
    private ShaderDocuments m_documents = null!;
    private IEditorPreviewService? m_previews;
    private IEditorInteractionHost m_interactions = null!;
    private EventHub? m_events;

    /// <summary>
    /// Gets the last compilation result while the checked draft is current.
    /// </summary>
    /// <param name="id">
    /// The handle issued by shader/check.
    /// </param>
    /// <returns>
    /// The current result or null after retirement.
    /// </returns>
    public EditorShaderDraftCompilationSnapshot? Read(Guid id) => m_checks.GetValueOrDefault(id)?.result;

    /// <summary>
    /// Submits the same preview render request as attached clients.
    /// </summary>
    /// <param name="client">
    /// The client that started the check.
    /// </param>
    /// <param name="id">
    /// Check identity.
    /// </param>
    /// <param name="width">
    /// Width in device pixels.
    /// </param>
    /// <param name="height">
    /// Height in device pixels.
    /// </param>
    /// <returns>
    /// The render request result.
    /// </returns>
    public EditorActionResult RenderPreview(
        EditorActionClient client,
        Guid id,
        int width,
        int height
    ) => client.Execute(
        m_interactions.CreateRequest(
            "shader/preview-render",
            new ShaderPreviewSize { checkID = id, width = width, height = height }
        )
    );

    /// <summary>
    /// Draws a checked preview into the caller's active presentation surface.
    /// </summary>
    /// <param name="id">
    /// The current preview handle.
    /// </param>
    /// <param name="size">
    /// Logical drawing extent.
    /// </param>
    public void Draw(
        Guid id,
        Vector2 size
    ) {
        if (m_checks.TryGetValue(id, out Check? check) && check.handle.isValid)
        {
            m_previews?.Draw(check.handle, size);
        }
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        context.services.TryGet(out m_compiler);
        context.services.TryGet(out m_previews);
        m_providers = context.modules.Get<ShaderPreviewProviders>();
        m_documents = context.modules.Get<ShaderDocuments>();
        m_interactions = context.services.Get<IEditorInteractionHost>();
        m_events = m_interactions.events.CreateHub();
        m_events.Listen<EditorActionClientRetiringEvent>(message =>
        {
            foreach (Check check in m_checks.Values.Where(item => item.client == message.clientID).ToArray())
            {
                Release(check);
            }
        });
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        foreach (Check check in m_checks.Values)
        {
            if (!m_documents.IsCurrent(check.asset, check.snapshot.token))
            {
                Release(check);
                continue;
            }
            if (check.result?.state == EditorShaderCompilationState.Compiling)
            {
                Compile(check);
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_events?.Dispose();
        m_events = null;
        foreach (Check check in m_checks.Values.ToArray())
        {
            Release(check);
        }
    }

    internal EditorActionResult Start(
        Guid client,
        Guid asset
    ) {
        if (client == Guid.Empty)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Shader checks require an action client.");
        }
        if (m_compiler is null || m_checks.Count >= 32)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "No shader compiler or free check slot is available.");
        }
        ShaderGraphSnapshot snapshot = m_documents.ReadGraph(asset);
        if (!snapshot.isAvailable || ShaderGraphNodes.IsNodeGraph(snapshot.document))
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "An available root shader graph is required.");
        }
        var check = new Check(client, asset, snapshot, m_providers.PrepareDraft(snapshot.document));
        try
        {
            Compile(check);
            m_checks.Add(check.id, check);
        }
        catch
        {
            Release(check);
            throw;
        }
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string> { ["checkID"] = check.id.ToString("D") });
    }

    internal Check Get(Guid id)
        => m_checks.TryGetValue(id, out Check? check) && m_documents.IsCurrent(check.asset, check.snapshot.token)
           ? check
           : throw new ArgumentException("The shader check is unavailable or stale.");

    internal EditorActionResult Preview(
        Guid client,
        Guid id
    ) {
        Check check = Get(id);
        if (check.client != client || m_previews is null || check.result?.artifact is not { } artifact
            || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || !assets.pipeline.TryLoad(check.asset, out ShaderAsset? shader) || shader is null || shader.isMissing
        ) {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "Preview requires a compiled draft and imported shader.");
        }
        check.definition = m_compiler!.ReadDefinition(artifact);
        check.material = new MaterialAsset { shader = shader };
        return EditorActionResult.Success();
    }

    internal EditorActionResult Render(
        Guid client,
        ShaderPreviewSize size
    ) {
        Check check = Get(size.checkID);
        if (check.client != client || check.material is null || check.definition is null || check.result?.artifact is not { } artifact
            || size.width is < 1 or > 2048 || size.height is < 1 or > 2048
        ) {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "Start a preview and supply a valid size up to 2048.");
        }
        var preview = new ShaderPreviewContext(
            new RenderPersistentResourceID(check.resource),
            check.material,
            artifact,
            check.definition,
            check.reporter,
            size.width,
            size.height
        );
        bool ready = m_providers.TryRender(preview, m_previews!, out EditorPreviewHandle handle, out string? reason);
        check.handle = ready ? handle : default;
        check.message = reason ?? string.Join(
            "\n",
            check.diagnostics.Capture()
                .SelectMany(report => report.diagnostics)
                .Select(item => item.message)
        );
        return reason is null ? EditorActionResult.Success() : EditorActionResult.Failure(EditorActionStatus.Unavailable, reason);
    }

    internal EditorActionResult Stop(
        Guid client,
        Guid id
    ) {
        if (!m_checks.TryGetValue(id, out Check? check) || check.client != client)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The check is not owned by this client.");
        }
        Release(check);
        return EditorActionResult.Success();
    }

    private void Compile(Check check)
        => check.result = m_compiler!.RequestDraft(check.id, check.graph, check.snapshot.revision, RenderShaderVariant.empty);

    private void Release(Check check)
    {
        m_checks.Remove(check.id);
        try
        {
            if (check.material is not null)
            {
                if (m_interactions.TryGetModule(out IEditorDocumentRenderer? documents))
                {
                    documents?.Release(check.resource);
                }
                m_previews?.ReleaseRendered(check.resource);
            }
        }
        finally
        {
            check.reporter.Dispose();
            m_compiler?.ReleaseDraft(check.id);
        }
    }

    internal sealed class Check
    {
        internal readonly Guid id = Guid.NewGuid();
        internal readonly DiagnosticHub diagnostics = new();
        internal readonly DiagnosticReporter reporter;
        internal readonly Guid client;
        internal readonly Guid asset;
        internal readonly ShaderGraphSnapshot snapshot;
        internal readonly GraphDocument graph;
        internal EditorShaderDraftCompilationSnapshot? result;
        internal EditorPreviewHandle handle;
        internal ShaderDefinition? definition;
        internal MaterialAsset? material;
        internal string message = string.Empty;

        internal Check(
            Guid client,
            Guid asset,
            ShaderGraphSnapshot snapshot,
            GraphDocument graph
        ) {
            this.client = client;
            this.asset = asset;
            this.snapshot = snapshot;
            this.graph = graph;
            this.reporter = diagnostics.CreateReporter(new DiagnosticSource("shader-graph-preview", "Shader Graph Preview"));
        }

        internal string resource => $"shader-graph-preview/{id:N}";
    }
}
