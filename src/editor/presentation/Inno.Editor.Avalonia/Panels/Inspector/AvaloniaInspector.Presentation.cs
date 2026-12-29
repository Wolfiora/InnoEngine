using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    // Compares the scene element facts that Inspector controls are built from. Revisions and sibling order are excluded.
    private static bool PresentsSameElements(
        SceneObjectSnapshot[] left,
        SceneObjectSnapshot[] right
    ) {
        if (left.Length != right.Length)
        {
            return false;
        }
        for (int index = 0; index < left.Length; index++)
        {
            SceneObjectSnapshot a = left[index];
            SceneObjectSnapshot b = right[index];
            if (a.reference != b.reference || a.kind != b.kind || a.typeID != b.typeID || a.typeName != b.typeName
                || a.name != b.name || a.isEditable != b.isEditable || a.isDirty != b.isDirty || a.isMissing != b.isMissing
                || a.isEnabled != b.isEnabled || a.tag != b.tag || a.layerIndex != b.layerIndex
                || a.collectionIndex != b.collectionIndex
            ) {
                return false;
            }
        }
        return true;
    }
}
