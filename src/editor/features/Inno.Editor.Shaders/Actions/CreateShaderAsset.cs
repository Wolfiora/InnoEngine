using System;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.CREATE_ASSET,
    transactional = true,
    description = "Creates a new shader graph asset in a project folder."
)]
internal sealed class CreateShaderAsset(
    AssetPipeline assets,
    SerializationRegistry serialization,
    ShaderGraphDefinitions definitions,
    AssetEditingModule browser
) : EditorArgumentAction<AssetCreationRequest>
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();

    private readonly GraphDocumentCodec m_graphCodec = new();

    /// <summary>
    /// Evaluates the operation's current availability and presentation state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<AssetCreationRequest> context)
    {
        AssetPath path = AssetPath.Parse(context.argument.directory);
        return assets.sourceMounts.Any(mount => (
            mount.id == path.source
            && !mount.isReadOnly
            && Directory.Exists(mount.Resolve(path.localPath))
        ))
               && definitions.templates.templates.Any(template => template.id == context.argument.template)
               ? EditorActionAvailability.available
               : EditorActionAvailability.Unavailable("The Shader template or writable destination is unavailable.");
    }

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetCreationRequest> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        AssetPath parent = AssetPath.Parse(context.argument.directory);
        AssetSourceMount mount = assets.sourceMounts.Single(mount => mount.id == parent.source);
        string prefix = parent.localPath.TrimEnd('/');
        if (prefix.Length != 0)
        {
            prefix += "/";
        }
        int index = 0;
        AssetPath path;
        do
        {
            path = new(parent.source, prefix + (index++ == 0 ? "New Shader" : "New Shader " + index) + ".ishader");
        }
        while (File.Exists(mount.Resolve(path.localPath)) || File.Exists(mount.Resolve(path.localPath) + ".imeta"));
        GraphDocument graph = definitions.templates.Create(
            context.argument.template,
            serialization,
            m_assetSerializationContext.Create(assets)
        );
        context.cancellationToken.ThrowIfCancellationRequested();
        AssetFileEntry created = browser.CreateSource(path, m_graphCodec.Encode(graph, serialization));
        return EditorActionResult.Success(EditorObjectReference.Capture(created));
    }
}
