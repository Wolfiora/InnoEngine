namespace Inno.Editor.Automation;

/// <summary>
/// Supplies explicit project and compiler locations to the product's windowless host composition.
/// </summary>
/// <param name="projectDirectory">
/// Absolute project root whose write ownership the host must acquire.
/// </param>
/// <param name="dotnetHost">
/// Selected SDK executable for formal project and plugin compilation.
/// </param>
/// <param name="discoveryDirectory">
/// Dedicated current-user directory for this host's automation endpoint.
/// </param>
public sealed record EditorCliHostRequest(
    string projectDirectory,
    string dotnetHost,
    string discoveryDirectory
);
