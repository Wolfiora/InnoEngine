using System.Collections.Generic;
using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.C_DELETE,
    priority: 100,
    transactional = true,
    description = "Deletes the target assets or folders from the project."
)]
internal sealed class DeleteAssetCommand(AssetEditingModule edits) : EditorAction<AssetFileEntry>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry> context)
    {
        AssetOperationValidation validation = edits.ValidateDeleteSelection(Targets(context));
        return validation.isValid ? EditorActionAvailability.available : EditorActionAvailability.Unavailable(validation.message);
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        edits.DeleteSelection(Targets(context));
        return EditorActionResult.Success();
    }

    private static IReadOnlyList<AssetFileEntry> Targets(EditorActionContext<AssetFileEntry> context)
        => context.targets.All(static target => target is AssetFileEntry) ? context.targets.Cast<AssetFileEntry>().ToArray() : [];
}
