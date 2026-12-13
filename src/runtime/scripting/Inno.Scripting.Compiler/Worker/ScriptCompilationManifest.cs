using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Freezes ordered Build selections, source text, managed images and target identity.
/// Workers can materialize this selection but cannot perform another SDK or package resolution.
/// </summary>
internal sealed record ScriptCompilationManifest(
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
) : IScriptCompilationEnvironmentProvider
{
    /// <summary>
    /// Returns only the SDK inputs selected by the host.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels materialization of the captured inputs.
    /// </param>
    /// <returns>
    /// The ordered SDK reference and symbol selection.
    /// </returns>
    public ScriptCompilationInputs Capture(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ScriptCompilationInputs(sdk, references, symbols, configuration);
    }

    internal void Verify(IScriptPresentationCompiler? compiler)
    {
        if (presentation is not null && presentation != compiler?.fingerprint)
        {
            throw new InvalidDataException("The presentation compiler differs from the selected script manifest.");
        }
        if (sources.includesEditor == (deployment is not null)
            || sources.includesEditor == (runtimeFiles is not null)
            || target != (deployment?.runtimeIdentifier ?? System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier)
        ) {
            throw new InvalidDataException("The script manifest does not match its runtime target.");
        }
        foreach (ScriptAssemblyInput assembly in sources.assemblies)
        {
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
}
