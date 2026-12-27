using System;
using System.Collections.Generic;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    // Compares the scene element facts that Inspector controls are built from. Revisions and sibling order are excluded.
    private sealed class PresentationComparer : IEqualityComparer<SceneObjectSnapshot>
    {
        internal static readonly PresentationComparer instance = new();

        public bool Equals(
            SceneObjectSnapshot? left,
            SceneObjectSnapshot? right
        ) => ReferenceEquals(left, right)
             || left is not null && right is not null && left.reference == right.reference && left.kind == right.kind
             && left.typeID == right.typeID && left.typeName == right.typeName && left.name == right.name
             && left.isEditable == right.isEditable && left.isDirty == right.isDirty && left.isMissing == right.isMissing
             && left.isEnabled == right.isEnabled && left.tag == right.tag && left.layerIndex == right.layerIndex
             && left.collectionIndex == right.collectionIndex;

        public int GetHashCode(SceneObjectSnapshot value) => HashCode.Combine(value.reference, value.kind, value.typeID, value.name);
    }
}
