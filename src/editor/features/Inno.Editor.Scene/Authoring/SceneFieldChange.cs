namespace Inno.Editor.Scene;

/// <summary>
/// A change prepared from one sampled field for an atomic multi-property edit.
/// </summary>
public sealed class SceneFieldChange
{
    internal SceneFieldChange(
        SceneField field,
        ScenePropertyAssignment assignment
    ) {
        target = field.target;
        selection = field.selection;
        client = field.client!;
        this.assignment = assignment;
    }

    internal SceneTarget target { get; }
    internal SceneSelectionMatch? selection { get; }
    internal SceneAuthoringClient client { get; }
    internal ScenePropertyAssignment assignment { get; }
}
