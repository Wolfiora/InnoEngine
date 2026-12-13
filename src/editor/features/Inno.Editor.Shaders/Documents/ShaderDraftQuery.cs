using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorQuery("shader/draft", description = "Reads the open Shader graph, revision, typed ports and diagnostics.")]
internal sealed class ShaderDraftQuery(ShaderDocuments documents) : EditorQuery<Guid, ShaderDraftSnapshot>
{
    /// <inheritdoc/>
    protected override ShaderDraftSnapshot Capture(EditorQueryContext<Guid> context)
        => documents.CaptureDraft(context.argument);
}
