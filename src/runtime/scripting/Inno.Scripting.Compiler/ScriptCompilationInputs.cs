using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Describes framework references and predefined symbols selected by the authoring host's SDK.
/// </summary>
public sealed class ScriptCompilationInputs
{
    private readonly IReadOnlyList<string> m_frameworkHashes = [];

    internal ScriptCompilationInputs(ScriptCompilationManifest manifest)
        : this(manifest.sdk, manifest.references, manifest.symbols, manifest.configuration)
    {
        m_frameworkHashes = manifest.hashes;
    }

    /// <summary>
    /// Creates an ordered C# 14 and .NET 10 reference contract without retaining SDK objects.
    /// </summary>
    /// <param name="sdkIdentity">
    /// The exact SDK identity that evaluated this contract.
    /// </param>
    /// <param name="frameworkReferences">
    /// Absolute framework assembly paths in SDK resolution order. The first occurrence of each path wins.
    /// </param>
    /// <param name="predefinedSymbols">
    /// Framework and configuration symbols produced by SDK target execution.
    /// </param>
    /// <param name="configurationIdentity">
    /// Content identity of the SDK selection and inherited package configuration.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The identity, reference set or a reference path is invalid.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// A collection is null.
    /// </exception>
    public ScriptCompilationInputs(
        string sdkIdentity,
        IEnumerable<string> frameworkReferences,
        IEnumerable<string> predefinedSymbols,
        string configurationIdentity = ""
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(sdkIdentity);
        ArgumentNullException.ThrowIfNull(frameworkReferences);
        ArgumentNullException.ThrowIfNull(predefinedSymbols);
        ArgumentNullException.ThrowIfNull(configurationIdentity);
        string[] references = frameworkReferences.Distinct(StringComparer.Ordinal).ToArray();
        if (references.Length == 0 || references.Any(static path => !Path.IsPathFullyQualified(path)))
        {
            throw new ArgumentException("SDK framework references must be a nonempty set of absolute paths.", nameof(frameworkReferences));
        }
        string[] symbols = predefinedSymbols.Distinct(StringComparer.Ordinal).ToArray();
        if (symbols.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("SDK symbols must be nonempty.", nameof(predefinedSymbols));
        }

        this.sdkIdentity = sdkIdentity;
        this.configurationIdentity = configurationIdentity;
        this.frameworkReferences = Array.AsReadOnly(references);
        this.predefinedSymbols = Array.AsReadOnly(symbols);
    }

    /// <summary>
    /// Gets the exact SDK identity used for IDE consistency checks and artifact identity.
    /// </summary>
    public string sdkIdentity { get; }

    /// <summary>
    /// Gets the SDK-selected framework paths, whose content is frozen before Roslyn compilation.
    /// </summary>
    public IReadOnlyList<string> frameworkReferences { get; }

    /// <summary>
    /// Gets SDK-produced symbols shared by runtime compilation and IDE projects.
    /// </summary>
    public IReadOnlyList<string> predefinedSymbols { get; }

    /// <summary>
    /// Gets the content identity of the inherited Build selection.
    /// </summary>
    public string configurationIdentity { get; }

    // Engine compilation enables debug and tracing for explicit and implicit script assemblies alike.
    internal IReadOnlyList<string> GetDefines(
        ScriptAssemblyInput assembly,
        bool includeEditor
    ) => assembly.defines
        .Concat(predefinedSymbols)
        .Concat(["DEBUG", "TRACE"])
        .Concat(includeEditor ? ["INNO_EDITOR"] : [])
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)
        .ToImmutableArray();

    internal bool Matches(ScriptCompilationInputs other)
        => sdkIdentity == other.sdkIdentity
           && configurationIdentity == other.configurationIdentity
           && frameworkReferences.SequenceEqual(other.frameworkReferences, StringComparer.Ordinal)
           && predefinedSymbols.SequenceEqual(other.predefinedSymbols, StringComparer.Ordinal);

    internal IReadOnlyList<string> CaptureFrameworkHashes(CancellationToken cancellationToken)
    {
        ImmutableArray<string>.Builder hashes = ImmutableArray.CreateBuilder<string>(frameworkReferences.Count);
        foreach (string path in frameworkReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using FileStream stream = File.OpenRead(path);
            string digest = Convert.ToHexString(SHA256.HashData(stream));
            if (m_frameworkHashes.Count > 0 && m_frameworkHashes[hashes.Count] != digest)
            {
                throw new InvalidDataException($"SDK reference '{path}' changed after manifest capture.");
            }
            hashes.Add(digest);
        }
        return hashes.MoveToImmutable();
    }
}
