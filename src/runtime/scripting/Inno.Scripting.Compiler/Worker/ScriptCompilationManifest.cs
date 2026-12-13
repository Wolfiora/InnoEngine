using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Owns one ordered selection for compilation and projection. The constructor freezes the graph
/// both at discovery and on receipt because the transport materializes mutable lists.
/// </summary>
internal sealed class ScriptCompilationManifest : IScriptCompilationEnvironmentProvider
{
    /// <summary>
    /// Freezes a single captured or deserialized selection for a compiler operation.
    /// </summary>
    /// <param name="sdk">
    /// The SDK version selected by Build.
    /// </param>
    /// <param name="configuration">
    /// The digest of inherited SDK and package configuration.
    /// </param>
    /// <param name="symbols">
    /// The ordered symbols from SDK evaluation.
    /// </param>
    /// <param name="references">
    /// The ordered framework reference paths.
    /// </param>
    /// <param name="hashes">
    /// The SHA-256 digest for each framework reference in the same order.
    /// </param>
    /// <param name="target">
    /// The runtime identifier used for package and deployment selection.
    /// </param>
    /// <param name="sources">
    /// The source graph with its resolved managed images.
    /// </param>
    /// <param name="deployment">
    /// The selected Player directories for deployment or null for authoring.
    /// </param>
    /// <param name="runtimeFiles">
    /// The selected Player file paths and their content hashes, when deploying.
    /// </param>
    /// <param name="presentation">
    /// The required presentation compiler fingerprint, when applicable.
    /// </param>
    /// <param name="host">
    /// The host executable for worker presentation compilation, when available.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The framework inventory is incomplete or the deployment selection contradicts the target.
    /// </exception>
    public ScriptCompilationManifest(
        string sdk,
        string configuration,
        IReadOnlyList<string> symbols,
        IReadOnlyList<string> references,
        IReadOnlyList<string> hashes,
        string target,
        ScriptSourceSet sources,
        ScriptRuntimeDeploymentInputs? deployment,
        IReadOnlyDictionary<string, string>? runtimeFiles,
        string? presentation,
        string? host
    ) {
        if (references.Count != hashes.Count || references.Count is 0 or > 2_048)
        {
            throw new InvalidDataException("The framework reference selection is incomplete or oversized.");
        }
        if (sources.includesEditor == (deployment is not null)
            || sources.includesEditor == (runtimeFiles is not null)
            || runtimeFiles is { Count: 0 }
            || target != (deployment?.runtimeIdentifier ?? RuntimeInformation.RuntimeIdentifier)
        ) {
            throw new InvalidDataException($"The script manifest does not match runtime target '{target}'.");
        }

        this.sdk = sdk;
        this.configuration = configuration;
        this.symbols = symbols.ToImmutableArray();
        this.references = references.ToImmutableArray();
        this.hashes = hashes.ToImmutableArray();
        this.target = target;
        this.sources = Freeze(sources);
        this.deployment = deployment;
        this.runtimeFiles = runtimeFiles?.ToImmutableSortedDictionary(StringComparer.Ordinal);
        this.presentation = presentation;
        this.host = host;
    }

    /// <summary>
    /// Gets the SDK version selected by Build.
    /// </summary>
    public string sdk { get; }

    /// <summary>
    /// Gets the digest of inherited SDK and package configuration.
    /// </summary>
    public string configuration { get; }

    /// <summary>
    /// Gets the ordered symbols from SDK evaluation.
    /// </summary>
    public IReadOnlyList<string> symbols { get; }

    /// <summary>
    /// Gets the ordered framework reference paths.
    /// </summary>
    public IReadOnlyList<string> references { get; }

    /// <summary>
    /// Gets the SHA-256 digest for each framework reference in the same order.
    /// </summary>
    public IReadOnlyList<string> hashes { get; }

    /// <summary>
    /// Gets the runtime identifier used for package and deployment selection.
    /// </summary>
    public string target { get; }

    /// <summary>
    /// Gets the source graph with its resolved managed images.
    /// </summary>
    public ScriptSourceSet sources { get; }

    /// <summary>
    /// Gets the selected Player directories for deployment or null for authoring.
    /// </summary>
    public ScriptRuntimeDeploymentInputs? deployment { get; }

    /// <summary>
    /// Gets the selected Player file paths and their content hashes, when deploying.
    /// </summary>
    public IReadOnlyDictionary<string, string>? runtimeFiles { get; }

    /// <summary>
    /// Gets the required presentation compiler fingerprint, when applicable.
    /// </summary>
    public string? presentation { get; }

    /// <summary>
    /// Gets the host executable for worker presentation compilation, when available.
    /// </summary>
    public string? host { get; }

    /// <inheritdoc/>
    public ScriptCompilationInputs Capture(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ScriptCompilationInputs(this);
    }

    internal void Verify(IScriptPresentationCompiler? compiler)
    {
        bool requiresPresentation = sources.assemblies.Any(static assembly => assembly.editorPresentation);
        if (requiresPresentation != (presentation is not null)
            || (requiresPresentation && presentation != compiler?.fingerprint)
        ) {
            throw new InvalidDataException("The presentation compiler differs from the selected script manifest.");
        }

        foreach (ScriptAssemblyInput assembly in sources.assemblies)
        {
            foreach (ScriptSourceInput source in assembly.sources.Concat(assembly.presentationSources))
            {
                VerifySource(source);
            }
            foreach (ScriptManagedReference reference in assembly.managedArtifacts.Concat(assembly.packageCompileReferences))
            {
                string digest = Convert.ToHexString(SHA256.HashData(reference.image.AsSpan()));
                if (!digest.Equals(reference.fingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Script reference '{reference.sourcePath}' failed content verification.");
                }
                reference.ValidateTarget(assembly.scope, target);
            }
        }
    }

    private ScriptSourceSet Freeze(ScriptSourceSet graph)
        => graph with
    {
        gameSources = graph.gameSources.ToImmutableArray(),
        editorSources = graph.editorSources.ToImmutableArray(),
        definitions = graph.definitions.Select(definition => definition with
        {
            references = definition.references.ToImmutableArray(),
            managedReferences = FreezeReferences(definition.managedReferences),
            packageReferences = definition.packageReferences.ToImmutableArray(),
            defines = definition.defines.ToImmutableArray()
        }).ToImmutableArray(),
        assemblies = graph.assemblies.Select(assembly => assembly with
        {
            sources = assembly.sources.ToImmutableArray(),
            presentationSources = assembly.presentationSources.ToImmutableArray(),
            references = assembly.references.ToImmutableArray(),
            managedReferences = FreezeReferences(assembly.managedReferences),
            packageReferences = assembly.packageReferences.ToImmutableArray(),
            packageCompileReferences = FreezeReferences(assembly.packageCompileReferences),
            packageRuntimeReferences = FreezeReferences(assembly.packageRuntimeReferences),
            defines = assembly.defines.ToImmutableArray()
        }).ToImmutableArray()
    };

    private ImmutableArray<ScriptManagedReference> FreezeReferences(IReadOnlyList<ScriptManagedReference> images)
        => images.Select(static image => image with
        {
            assemblyReferences = image.assemblyReferences.ToImmutableArray()
        }).ToImmutableArray();

    private void VerifySource(ScriptSourceInput source)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(source.snapshotSource);
        if (Convert.ToHexString(SHA256.HashData(bytes)) == source.contentHash)
        {
            return;
        }

        // StreamReader consumes the BOM. Presentation artifacts may retain their original UTF-16 or UTF-32 encoding.
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Encoding[] encodings =
        [
            Encoding.UTF8,
            Encoding.Unicode,
            Encoding.BigEndianUnicode,
            Encoding.UTF32,
            Encoding.GetEncoding("utf-32BE")
        ];
        foreach (Encoding encoding in encodings)
        {
            hash.AppendData(encoding.Preamble);
            hash.AppendData(encoding == Encoding.UTF8 ? bytes : encoding.GetBytes(source.snapshotSource));
            if (Convert.ToHexString(hash.GetHashAndReset()) == source.contentHash)
            {
                return;
            }
        }
        throw new InvalidDataException($"Script source '{source.sourcePath}' failed content verification.");
    }
}
