using System;
using System.IO;
using System.Runtime.InteropServices;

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
    /// Creates a Player selection and binds an omitted runtime identifier to the calling host.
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
    /// A directory is empty or relative, or the supplied runtime identifier contains invalid characters.
    /// </exception>
    public ScriptRuntimeDeploymentInputs(
        string referenceDirectory,
        string generatorDirectory,
        string? runtimeIdentifier = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(generatorDirectory);
        runtimeIdentifier ??= RuntimeInformation.RuntimeIdentifier;
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);
        if (runtimeIdentifier.AsSpan().ContainsAnyExcept(
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._".AsSpan()
        )) {
            throw new ArgumentException($"Invalid Player runtime identifier '{runtimeIdentifier}'.", nameof(runtimeIdentifier));
        }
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
    /// Gets the runtime identifier selected by the caller before dispatch to a compiler worker.
    /// </summary>
    public string runtimeIdentifier { get; }
}
