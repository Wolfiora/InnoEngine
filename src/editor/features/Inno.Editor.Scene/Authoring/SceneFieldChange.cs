namespace Inno.Editor.Scene;

/// <summary>
/// A change prepared from one sampled field for an atomic multi-property edit.
/// </summary>
public sealed class SceneFieldChange
{
    internal SceneFieldChange(
        SceneTarget target,
        ScenePropertyAssignment assignment
    ) {
        this.target = target;
        this.assignment = assignment;
    }

    internal SceneTarget target { get; }
    internal ScenePropertyAssignment assignment { get; }
}
