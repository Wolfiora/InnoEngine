namespace Inno.Scripting.Compiler;

/// <summary>
/// Identifies a staged presentation resource to embed in a script assembly.
/// </summary>
/// <param name="name">
/// The managed manifest resource name.
/// </param>
/// <param name="path">
/// The file containing the resource bytes.
/// </param>
public sealed record ScriptPresentationResource(
    string name,
    string path
);
