using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptManifestCapture(ScriptCompilerOptions options)
{
    private readonly ScriptPackageResolver m_packages = new();

    internal ValueTask<ScriptCompilationManifest> CaptureAsync(
        ScriptSourceSet discovered,
        ScriptRuntimeDeploymentInputs? deployment,
        CancellationToken cancellationToken
    ) => CaptureAsync(discovered, deployment, options.compilationEnvironment.Capture(cancellationToken), cancellationToken);

    internal async ValueTask<ScriptCompilationManifest> CaptureAsync(
        ScriptSourceSet discovered,
        ScriptRuntimeDeploymentInputs? deployment,
        ScriptCompilationInputs inputs,
        CancellationToken cancellationToken
    ) {
        string target = deployment?.runtimeIdentifier ?? RuntimeInformation.RuntimeIdentifier;
        IReadOnlyList<string> hashes = inputs.CaptureFrameworkHashes(cancellationToken);
        ScriptSourceSet resolved = await m_packages.ResolveAsync(
            options.compilationEnvironment,
            discovered,
            target,
            refresh: !discovered.includesEditor,
            cancellationToken
        ).ConfigureAwait(false);
        if (discovered.assemblies.Any(static assembly => assembly.packageReferences.Count > 0)
            && !inputs.Matches(options.compilationEnvironment.Capture(cancellationToken))
        ) {
            throw new InvalidDataException("The selected SDK or inherited configuration changed during package restore.");
        }

        return new ScriptCompilationManifest(
            inputs.sdkIdentity,
            inputs.configurationIdentity,
            inputs.predefinedSymbols,
            inputs.frameworkReferences,
            hashes,
            target,
            resolved,
            deployment,
            deployment is null ? null : new ScriptDeploymentReferenceResolver().Capture(deployment, cancellationToken),
            resolved.assemblies.Any(static assembly => assembly.editorPresentation) ? options.presentationCompiler!.fingerprint : null,
            options.workerHost
        );
    }
}
