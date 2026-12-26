using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// A verified hierarchy update between consecutive Editor publications.
/// </summary>
/// <param name="previous">
/// Required baseline version.
/// </param>
/// <param name="version">
/// New version.
/// </param>
/// <param name="changed">
/// New or changed scene and object rows.
/// </param>
/// <param name="removed">
/// Removed object addresses.
/// </param>
public sealed record SceneHierarchyChange(
    ulong previous,
    ulong version,
    IReadOnlyList<SceneObjectSnapshot> changed,
    IReadOnlyList<EditorObjectReference> removed
);
