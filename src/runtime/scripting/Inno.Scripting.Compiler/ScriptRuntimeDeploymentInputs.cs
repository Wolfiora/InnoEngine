using System;
using System.IO;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Identifies the verified runtime references and registration generators selected by the owning product.
/// </summary>
/// <remarks>
/// The caller retains the Support Pack's read lease until compilation completes, including cancellation.
/// Compilation freezes reference bytes and validates generator contracts before compiling project sources.
/// No directory is searched for replacement inputs when the selected closure is incomplete.
/// </remarks>
public sealed class ScriptRuntimeDeploymentInputs
{
    /// <summary>
    /// Identifies explicit input directories without loading or compiling their contents.
    /// </summary>
    /// <param name="referenceDirectory">
    /// The selected Player's absolute runtime reference directory.
    /// </param>
    /// <param name="generatorDirectory">
    /// The selected Player's absolute registration analyzer directory.
    /// </param>
    /// <param name="runtimeIdentifier">
    /// The selected Player's runtime identifier. Omit it when targeting the current host.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A directory is empty or is not absolute.
    /// </exception>
    public ScriptRuntimeDeploymentInputs(
        string referenceDirectory,
        string generatorDirectory,
        string? runtimeIdentifier = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(generatorDirectory);
        if (!Path.IsPathFullyQualified(referenceDirectory) || !Path.IsPathFullyQualified(generatorDirectory))
        {
            throw new ArgumentException("Runtime deployment inputs require explicit absolute directories.");
        }
        this.referenceDirectory = Path.GetFullPath(referenceDirectory);
        this.generatorDirectory = Path.GetFullPath(generatorDirectory);
        this.runtimeIdentifier = runtimeIdentifier;
    }

    /// <summary>
    /// Gets the selected runtime reference directory.
    /// </summary>
    public string referenceDirectory { get; }

    /// <summary>
    /// Gets the selected registration analyzer directory.
    /// </summary>
    public string generatorDirectory { get; }

    /// <summary>
    /// Gets the selected Player's runtime identifier, or null for the current host.
    /// </summary>
    public string? runtimeIdentifier { get; }
}
