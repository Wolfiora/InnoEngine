namespace Inno.Editor.ProjectTests;

/// <summary>
/// Describes one discovered project test.
/// </summary>
/// <param name="id">
/// The full type name and method name, qualified by the declaring assembly and method signature when identities collide.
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
);
