using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Compiles presentation resources for Editor assemblies using the interactive host's toolchain.
/// </summary>
public interface IScriptPresentationCompiler
{
    /// <summary>
    /// Gets the fingerprint of the presentation toolchain and host references for incremental compilation.
    /// </summary>
    string fingerprint { get; }

    /// <summary>
    /// Gets file-backed host references available to marked Editor assemblies.
    /// </summary>
    IReadOnlyList<string> referencePaths { get; }

    /// <summary>
    /// Gets the additional asset extensions supported by this presentation compiler.
    /// </summary>
    IReadOnlyList<string> sourceExtensions { get; }

    /// <summary>
    /// Prepares a resource from the captured presentation sources for one assembly.
    /// </summary>
    /// <param name="stagingDirectory">
    /// The temporary directory owned by this assembly compilation.
    /// </param>
    /// <param name="sources">
    /// Immutable source snapshots keyed by paths relative to the assembly definition.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation before the resource is embedded.
    /// </param>
    /// <returns>
    /// The prepared resource, or null if there is no resource to embed.
    /// </returns>
    ValueTask<ScriptPresentationResource?> PrepareAsync(
        string stagingDirectory,
        IReadOnlyDictionary<string, string> sources,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Completes presentation compilation before the staging assembly can be published.
    /// </summary>
    /// <param name="assemblyPath">
    /// The staging assembly to update while preserving its managed identity.
    /// </param>
    /// <param name="referencePaths">
    /// The file-backed implementation references used by the emitted assembly.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels compilation before publication.
    /// </param>
    /// <returns>
    /// The compilation operation. Throw on failure to discard the candidate assembly.
    /// </returns>
    ValueTask CompleteAsync(
        string assemblyPath,
        IReadOnlyList<string> referencePaths,
        CancellationToken cancellationToken
    );
}
