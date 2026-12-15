using Inno.Assets;
using Inno.References;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Provides content from the owner's current deployment.
/// </summary>
public interface IRuntimeContent
{
    /// <summary>
    /// Gets the artifact reader for this deployment.
    /// </summary>
    [Inno.Scripting.Api.ScriptingApiIgnore]
    IAssetArtifactLookup artifacts { get; }

    /// <summary>
    /// Captures the current content generation for a bounded read.
    /// </summary>
    /// <returns>
    /// A scope the caller must dispose after reading.
    /// </returns>
    ContentReadScope OpenReadScope();
}
