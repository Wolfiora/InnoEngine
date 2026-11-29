using System.Collections.Generic;
using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.C_MOVE,
    transactional = true,
    description = "Moves the target assets or folders to another project folder."
)]
internal sealed class MoveAssetAction(AssetEditingModule edits) : EditorAction<AssetFileEntry, string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, string> context)
        => edits.CanMoveSelection(Targets(context), context.argument)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The selected sources cannot move to this destination.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        edits.MoveSelection(Targets(context), context.argument);
        return EditorActionResult.Success();
    }

    private static IReadOnlyList<AssetFileEntry> Targets(EditorActionContext<AssetFileEntry, string> context)
        => context.targets.All(static target => target is AssetFileEntry) ? context.targets.Cast<AssetFileEntry>().ToArray() : [];
}
