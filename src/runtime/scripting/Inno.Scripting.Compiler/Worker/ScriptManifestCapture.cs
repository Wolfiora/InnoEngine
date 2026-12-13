using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptManifestCapture(ScriptCompilerOptions options)
{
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
        ScriptSourceSet resolved = await ScriptPackageResolver.ResolveAsync(
            options.compilationEnvironment,
            discovered,
            target,
            refresh: !discovered.includesEditor,
            cancellationToken
        ).ConfigureAwait(false);
        string[] hashes = inputs.frameworkReferences.Select(path =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }).ToArray();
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
