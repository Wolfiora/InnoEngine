using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;
using Inno.Extensibility.Modules;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Activates only the verified module closure supplied by the project test launcher.
/// </summary>
/// <param name="modules">
/// The worker's private module owner.
/// </param>
/// <param name="createSource">
/// Platform module factory for the verified directory.
/// </param>
public sealed class ScriptTestLoader(
    ModuleHost modules,
    Func<ScriptExecutionModule, string, IModuleSource> createSource
) {
    private readonly PathBoundary m_paths = new();

    /// <summary>
    /// Verifies all fingerprints before activating a single module generation.
    /// </summary>
    /// <param name="directory">
    /// Project root selected at launch.
    /// </param>
    /// <param name="payload">
    /// Authenticated deployment descriptor.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels artifact verification.
    /// </param>
    /// <returns>
    /// The activated catalog token.
    /// </returns>
    public async Task<Guid> ActivateAsync(
        string directory,
        byte[] payload,
        CancellationToken cancellationToken
    ) {
        ProjectTestDeployment deployment = JsonSerializer.Deserialize<ProjectTestDeployment>(payload)
                                           ?? throw new InvalidDataException("Missing test deployment.");
        string root = await VerifyAsync(directory, deployment, cancellationToken).ConfigureAwait(false);
        IModuleSource[] sources = deployment.modules.Select(module => createSource(module, root)).ToArray();
        using AssemblyReloadSession reload = modules.BeginReload(sources);
        reload.Activate();
        reload.Complete();
        return deployment.generation;
    }

    private async Task<string> VerifyAsync(
        string directory,
        ProjectTestDeployment deployment,
        CancellationToken cancellationToken
    ) {
        string root = Path.Combine(directory, "Library", "Artifacts", "ScriptAssemblies");
        string candidate = m_paths.RequireUnlinkedPath(root, deployment.directory);
        if (deployment.generation == Guid.Empty || deployment.artifacts.Count > 16_384
            || deployment.modules.Length > deployment.artifacts.Count
        ) {
            throw new InvalidDataException("Invalid project test deployment.");
        }
        foreach (ScriptExecutionModule module in deployment.modules)
        {
            if (!deployment.artifacts.ContainsKey(module.primary)
                || module.preload.Any(file => !deployment.artifacts.ContainsKey(file))
            ) {
                throw new InvalidDataException("A test module references an undeclared artifact.");
            }
        }
        foreach ((string file, string fingerprint) in deployment.artifacts)
        {
            if (string.IsNullOrWhiteSpace(file) || Path.GetFileName(file) != file)
            {
                throw new InvalidDataException("Invalid test artifact filename.");
            }
            string path = m_paths.RequireUnlinkedPath(candidate, Path.Combine(candidate, file));
            await using FileStream stream = File.OpenRead(path);
            byte[] digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(Convert.ToHexString(digest), fingerprint, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Test artifact '{file}' has changed.");
            }
        }
        return candidate;
    }
}
