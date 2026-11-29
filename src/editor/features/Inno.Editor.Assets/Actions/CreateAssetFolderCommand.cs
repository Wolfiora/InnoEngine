using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.C_CREATE_FOLDER,
    transactional = true,
    description = "Creates a new folder in the project asset tree."
)]
internal sealed class CreateAssetFolderCommand(AssetEditingModule edits) : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<string> context)
        => edits.pipeline.isInitialized && IsWritableDirectory(context.argument)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The destination directory is unavailable or read-only.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        AssetFileEntry created = edits.CreateDirectory(AssetPath.Parse(context.argument));
        return EditorActionResult.Success(EditorObjectReference.Capture(created));
    }

    private bool IsWritableDirectory(string directory)
    {
        AssetPath path = AssetPath.Parse(directory);
        AssetSourceMount? mount = edits.pipeline.sourceMounts.FirstOrDefault(candidate => candidate.id == path.source);
        return mount is { isReadOnly: false }
               && (path.localPath.Length == 0 || edits.pipeline.TryGetFileSystemEntry(path, out AssetFileEntry entry) && entry.isDirectory);
    }
}
