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
    ShaderActionIDs.COPY_TO_PROJECT,
    transactional = true,
    description = "Copies the target shader into the project as an editable asset."
)]
internal sealed class CopyShaderToProject(
    ShaderDocuments owner,
    AssetEditingModule browser,
    AssetPipeline assets,
    SerializationRegistry serialization
) : ShaderGraphSelectionAction(owner, requiresNodes: false, writes: false)
{
    private readonly GraphDocumentCodec m_graphCodec = new();

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
    {
        EditorActionResult? failure = documents.PrepareSelection(context, out ShaderDocument source, out ShaderGraphSnapshot snapshot);
        if (failure is not null)
        {
            return failure;
        }
        AssetSourceMount mount = assets.sourceMounts.Single(value => value.id == new AssetSourceID());
        string name = Path.GetFileNameWithoutExtension(source.path.localPath) + " Copy";
        var destination = new AssetPath(new AssetSourceID(), name + ".ishader");
        for (int index = 2; File.Exists(mount.Resolve(destination.localPath))
                            || File.Exists(mount.Resolve(destination.localPath) + ".imeta"); index++
        ) {
            destination = new AssetPath(new AssetSourceID(), name + " " + index + ".ishader");
        }
        AssetFileEntry entry = browser.CreateSource(destination, m_graphCodec.Encode(snapshot.document, serialization));
        return new EditorActionResult(new EditorObjectReference(entry));
    }
}
