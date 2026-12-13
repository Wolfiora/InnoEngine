using Inno.Build.Toolchains;

namespace Inno.Build.BrowserWasm32;

/// <summary>
/// Owns the target's native library formats and linker policy.
/// </summary>
public sealed class BrowserWasm32LinkerSettings
{
    /// <summary>
    /// Gets the archive naming plan shared by the selected Browser product.
    /// </summary>
    public NativeLinkPlan plan { get; } = new(staticLibraryExtension: ".a");
}
