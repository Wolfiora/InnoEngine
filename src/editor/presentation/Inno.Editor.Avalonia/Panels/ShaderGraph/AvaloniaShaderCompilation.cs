using System;
using System.Numerics;
using Inno.Core.Collections;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Rendering.Assets;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.shader-compilation")]
internal sealed class AvaloniaShaderCompilation : EditorModule
{
    private EditorShaderCompilation m_compiler = null!;
    private ShaderPreviewProviders m_providers = null!;
    private IEditorPreviewService m_previews = null!;
    private IEditorInteractionHost m_interactions = null!;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_compiler = context.services.Get<EditorShaderCompilation>();
        m_providers = context.modules.Get<ShaderPreviewProviders>();
        m_previews = context.services.Get<IEditorPreviewService>();
        m_interactions = context.services.Get<IEditorInteractionHost>();
    }

    internal EditorShaderDraftCompilationSnapshot Check(
        Guid owner,
        GraphDocument draft,
        ulong revision
    ) => m_compiler.RequestDraft(owner, draft, revision, RenderShaderVariant.empty);

    internal GraphDocument PrepareDraft(GraphDocument draft) => m_providers.PrepareDraft(draft);

    internal ShaderDefinition ReadDefinition(RenderShaderArtifact artifact) => m_compiler.ReadDefinition(artifact);

    internal bool TryRender(
        ShaderPreviewContext context,
        out EditorPreviewHandle handle,
        out string? reason
    ) => m_providers.TryRender(context, m_previews, out handle, out reason);

    internal void Draw(
        EditorPreviewHandle handle,
        Vector2 size
    ) => m_previews.Draw(handle, size);

    internal void ReleasePreview(string id)
    {
        if (m_interactions.TryGetModule(out IEditorDocumentRenderer? documents))
        {
            documents?.Release(id);
        }
        m_previews.ReleaseRendered(id);
    }

    internal void Release(Guid owner) => m_compiler.ReleaseDraft(owner);
}
