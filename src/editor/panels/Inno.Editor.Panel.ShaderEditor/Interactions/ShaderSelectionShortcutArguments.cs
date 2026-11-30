using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed class ShaderSelectionShortcutArguments(ShaderEditorWorkspace workspace) : EditorShortcutArguments
{
    /// <inheritdoc/>
    public override object? Capture(EditorShortcutContext context)
        => context.target is AssetFileEntry entry && workspace.TryGet(entry, out ShaderEditorWorkspace.Draft draft)
           ? workspace.CaptureSelection(draft)
           : null;
}
