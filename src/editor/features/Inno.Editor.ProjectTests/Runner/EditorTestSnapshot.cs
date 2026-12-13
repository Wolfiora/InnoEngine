using System;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Describes one discovered project test.
/// </summary>
/// <param name="id">
/// The full type name and method name in the current test catalog. Colliding names include an assembly and signature
/// qualifier. List tests again after a script reload because adding or removing an overload can change a test's ID.
/// </param>
/// <param name="kind">
/// Either <c>Editor</c> or <c>Play</c>.
/// </param>
/// <param name="scene">
/// The scene a Play test previews, or an empty string.
/// </param>
/// <param name="source">
/// The assembly that declares the test.
/// </param>
public sealed record EditorTestSnapshot(
    string id,
    string kind,
    string scene,
    string source
) {
    /// <summary>
    /// Gets the catalog token accepted by a generation-bound run.
    /// </summary>
    public Guid generation { get; init; }
}
