using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorModal("scripting.compilation", "Compiling Scripts", order: 100)]
internal sealed class ScriptCompilationModal(IEditorScriptCompilation scripting) : EditorProgressModal
{
    /// <inheritdoc/>
    public override bool isVisible => scripting.requiresExclusiveProgress;

    /// <inheritdoc/>
    public override EditorModalProgress progress
    {
        get
        {
            EditorScriptCompilationProgress snapshot = scripting.progress;
            return new(
                snapshot.operationID,
                snapshot.status,
                snapshot.fraction,
                snapshot.canCancel && !snapshot.cancellationRequested,
                snapshot.isApplying ? "Applying Scripts" : null
            );
        }
    }

    /// <inheritdoc/>
    public override void Cancel(long operationID) => scripting.CancelCompilation(operationID);
}
