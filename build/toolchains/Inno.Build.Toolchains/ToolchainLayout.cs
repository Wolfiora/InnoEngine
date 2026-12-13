namespace Inno.Build.Toolchains;

/// <summary>
/// Defines stable repository-relative names shared by native dependency toolchains.
/// </summary>
public readonly struct ToolchainLayout
{
    /// <summary>
    /// Identifies the repository marker used while resolving a toolchain workspace.
    /// </summary>
    public const string REPOSITORY_MARKER_FILE = "InnoEngine.sln";

    /// <summary>
    /// Identifies the directory containing checked-out native dependency sources.
    /// </summary>
    public const string EXTERNAL_DIRECTORY_NAME = "extern";

    /// <summary>
    /// Identifies the normalized debug configuration token.
    /// </summary>
    public const string DEBUG_CONFIGURATION = "debug";

    /// <summary>
    /// Identifies the normalized release configuration token.
    /// </summary>
    public const string RELEASE_CONFIGURATION = "release";
}
