using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Serialization;

namespace Inno.Build;

/// <summary>
/// Supplies isolated staging and profile data for target-specific offline artifact generation.
/// </summary>
public sealed class GameBuildContentContext
{
    /// <summary>
    /// Identifies the isolated target output and captures the profile and serialization used to produce it.
    /// </summary>
    /// <param name="profile">
    /// The profile identifying the target.
    /// </param>
    /// <param name="outputDirectory">
    /// The empty staging directory for target artifacts.
    /// </param>
    /// <param name="serialization">
    /// The serialization generation borrowed through completion of the operation.
    /// </param>
    public GameBuildContentContext(
        BuildProfile profile,
        string outputDirectory,
        SerializationGeneration serialization
    ) {
        this.profile = profile;
        this.outputDirectory = outputDirectory;
        this.serialization = serialization;
    }

    /// <summary>
    /// Gets the validated product and target profile.
    /// </summary>
    public BuildProfile profile { get; }

    /// <summary>
    /// Gets the empty staging directory that receives source-free target artifacts.
    /// </summary>
    public string outputDirectory { get; }

    /// <summary>
    /// Gets the immutable converter generation pinned by the surrounding build transaction.
    /// </summary>
    public SerializationGeneration serialization { get; }

    /// <summary>
    /// Compiles target artifacts and merges them without overwriting imported runtime content.
    /// </summary>
    /// <param name="compiler">
    /// The compiler bound to this operation's target.
    /// </param>
    /// <param name="rawContent">
    /// The operation-owned directory containing the exported runtime content.
    /// </param>
    /// <param name="rawContentReady">
    /// The export operation, or a completed task when the export has already finished.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels compilation and staging before publication.
    /// </param>
    /// <returns>
    /// An operation completing only after the target content has been merged.
    /// </returns>
    public async Task StageAsync(
        IGameContentCompiler compiler,
        string rawContent,
        Task rawContentReady,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(rawContentReady);
        ArgumentException.ThrowIfNullOrWhiteSpace(rawContent);
        if (compiler.target != profile.target)
        {
            throw new InvalidOperationException("The content compiler does not match the staging target.");
        }
        await compiler.CompileAsync(this, cancellationToken).ConfigureAwait(false);
        await rawContentReady.ConfigureAwait(false);
        await new BuildFileSystem().MergeDirectoryAsync(outputDirectory, rawContent, cancellationToken)
            .ConfigureAwait(false);
    }
}
