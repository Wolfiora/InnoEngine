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
        this.target = field.target;
        this.selection = field.selection;
        this.client = field.client!;
        this.assignment = assignment;
    }

    internal SceneTarget target { get; }
    internal SceneSelectionMatch? selection { get; }
    internal SceneAuthoringClient client { get; }
    internal ScenePropertyAssignment assignment { get; }
}
