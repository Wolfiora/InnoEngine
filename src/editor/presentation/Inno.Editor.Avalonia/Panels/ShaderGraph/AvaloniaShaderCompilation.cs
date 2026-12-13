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
internal sealed class AvaloniaShaderCompilation(
    EditorShaderCompilation compiler,
    ShaderPreviewProviders providers,
    IEditorPreviewService previews
) : EditorModule
{
    internal EditorShaderDraftCompilationSnapshot Check(
        Guid owner,
        GraphDocument draft,
        ulong revision
    ) => compiler.RequestDraft(owner, draft, revision, RenderShaderVariant.empty);

    internal GraphDocument PrepareDraft(GraphDocument draft) => providers.PrepareDraft(draft);

    internal ShaderDefinition ReadDefinition(RenderShaderArtifact artifact) => compiler.ReadDefinition(artifact);

    internal bool TryRender(
        ShaderPreviewContext context,
        out EditorPreviewHandle handle,
        out string? reason
    ) => providers.TryRender(context, previews, out handle, out reason);

    internal void Draw(
        EditorPreviewHandle handle,
        Vector2 size
    ) => previews.Draw(handle, size);

    internal void ReleasePreview(string id) => previews.ReleaseRendered(id);

    internal void Release(Guid owner) => compiler.ReleaseDraft(owner);
}
