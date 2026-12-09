using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(EditorModulePropertyEdit.ACTION, transactional = true, description = "Edits an Editor module property.")]
internal sealed class EditEditorModulePropertyAction(EditorModuleConfiguration configuration)
    : EditorArgumentAction<EditorModulePropertyEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<EditorModulePropertyEdit> context)
        => configuration.Edit(context.argument);
}
