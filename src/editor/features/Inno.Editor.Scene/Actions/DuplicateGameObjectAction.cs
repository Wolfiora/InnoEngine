using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.DUPLICATE_GAME_OBJECT,
    transactional = true,
    description = "Duplicates each target GameObject subtree under the same parent with new identities as one History entry; "
                  + "references inside the subtree point at the duplicate."
)]
internal sealed class DuplicateGameObjectAction(SceneEdits edits) : EditorAction<GameObject>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameObject> context)
        => context.targets.All(target => target is GameObject gameObject && edits.CanEdit(gameObject.scene))
           ? new EditorActionAvailability()
           : new EditorActionAvailability("Every target must be a GameObject in an editable scene.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameObject> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        return new EditorActionResult(
            edits
                .DuplicateGameObjects(context.targets.Cast<GameObject>().ToArray())
                .Select(static target => new EditorObjectReference(target))
                .ToArray()
        );
    }
}
