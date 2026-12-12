using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;
using Inno.Extensibility.Modules;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

internal sealed class ScriptExecutionArtifacts : IDisposable
{
    private const int ARTIFACT_LIMIT = 16_384;
    private const long BYTE_LIMIT = 4L * 1024 * 1024 * 1024;
    private const int COPY_BUFFER_SIZE = 65_536;
    private const string CONTENT_PREFIX = "content-";
    private const string CONTENT_SUFFIX = ".pack";

    private readonly string m_root;
    private string? m_directory;

    internal ScriptExecutionArtifacts(string projectDirectory)
    {
        m_root = GetRoot(projectDirectory);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_directory is not string directory)
        {
            return;
        }
        ProcessOwnedDirectory.RetireForCurrentProcessAsync(directory)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        m_directory = null;
    }

    internal async Task PrepareAsync(
        ScriptCompilationResult compilation,
        string? contentPackPath,
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        if (!compilation.success || compilation.outputDirectory is not string source)
        {
            throw new InvalidOperationException("Execution requires a published script compilation.");
        }
        string revision = Path.GetFileName(source);
        string? packName = null;
        IReadOnlyDictionary<string, string> fingerprints = compilation.artifactFingerprints;
        if (contentPackPath is not null)
        {
            contentPackPath = Path.GetFullPath(contentPackPath);
            packName = Path.GetFileName(contentPackPath);
            string packHash = ReadPackHash(packName);
            var combined = new Dictionary<string, string>(fingerprints, StringComparer.Ordinal);
            combined.Add(packName, packHash);
            fingerprints = combined;
        }
        await RetireExitedArtifactsAsync(cancellationToken).ConfigureAwait(false);
        Guid directoryID = Guid.NewGuid();
        string path = await ProcessOwnedDirectory
            .CreateForProcessAsync(m_root, directoryID.ToString("N"), cancellationToken)
            .ConfigureAwait(false);
        m_directory = path;
        var generation = new ScriptExecutionGeneration(
            revision,
            directoryID,
            fingerprints,
            compilation.moduleDeployments.Select(static module => new ScriptExecutionModule(
                module.moduleName,
                Path.GetFileName(module.mainAssemblyPath),
                module.domain == AssemblyDomain.InnoPlugin,
                module.scope == AssemblyScope.Editor,
                module.preloadAssemblyPaths.Select(static item => Path.GetFileName(item)).ToArray(),
                module.upstreamModuleNames,
                module.assemblyScopes.ToDictionary(static entry => entry.Key, static entry => entry.Value == AssemblyScope.Editor),
                module.managedDependencyNames
            )).ToArray(),
            packName
        );
        Validate(generation);
        long remaining = BYTE_LIMIT;
        var buffer = new byte[COPY_BUFFER_SIZE];
        foreach (string file in generation.artifacts.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string input = file == packName
                           ? PathBoundary.RequireUnlinkedPath(Path.GetDirectoryName(contentPackPath!)!, contentPackPath!)
                           : PathBoundary.RequireUnlinkedPath(source, Path.Combine(source, file));
            using var reader = new FileStream(
                input,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                COPY_BUFFER_SIZE,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            long length = reader.Length;
            remaining -= length;
            if (remaining < 0)
            {
                throw new InvalidDataException("The script execution artifacts exceed the candidate storage budget.");
            }
            using var writer = new FileStream(
                Path.Combine(path, file),
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                COPY_BUFFER_SIZE,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            while (length > 0)
            {
                Memory<byte> chunk = buffer.AsMemory(0, (int)Math.Min(length, buffer.Length));
                await reader.ReadExactlyAsync(chunk, cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                length -= chunk.Length;
            }
        }
        await generation.PrepareAsync(channel, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<string> VerifyAsync(
        string projectDirectory,
        ScriptExecutionGeneration generation,
        CancellationToken cancellationToken
    ) {
        Validate(generation);
        string root = GetRoot(projectDirectory);
        string directory = Path.Combine(root, generation.directoryID.ToString("N"));
        ProcessOwnedDirectory.RegisterCurrentProcess(root, directory);
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!generation.artifacts.ContainsKey(Path.GetFileName(entry)))
            {
                throw new InvalidDataException("The script execution directory contains an undeclared artifact.");
            }
        }
        long remaining = BYTE_LIMIT;
        foreach ((string file, string fingerprint) in generation.artifacts)
        {
            string path = PathBoundary.RequireUnlinkedPath(directory, Path.Combine(directory, file));
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                COPY_BUFFER_SIZE,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            remaining -= stream.Length;
            if (remaining < 0)
            {
                throw new InvalidDataException("The script execution artifacts exceed the candidate storage budget.");
            }
            byte[] digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            if (Convert.ToHexString(digest) != fingerprint)
            {
                throw new InvalidDataException($"Script execution artifact '{file}' does not match the compiled generation.");
            }
        }
        return directory;
    }

    private async Task RetireExitedArtifactsAsync(CancellationToken cancellationToken)
    {
        string ownerPath = PathBoundary.RequireUnlinkedPath(m_root, Path.Combine(m_root, "owner.lock"));
        using FileLease owner = await FileLease.AcquireAsync(
            ownerPath,
            TimeSpan.FromSeconds(5),
            cancellationToken
        ).ConfigureAwait(false);
        foreach (ProcessOwnedDirectoryDescriptor claim in ProcessOwnedDirectory.ReadClaims(m_root, cancellationToken))
        {
            if (claim.ownerState != ProcessOwnerState.Exited)
            {
                continue;
            }
            using FileLease lease = await FileLease.AcquireAsync(
                PathBoundary.RequireUnlinkedPath(m_root, claim.leasePath),
                TimeSpan.Zero,
                cancellationToken
            ).ConfigureAwait(false);
            Directory.Delete(PathBoundary.RequireUnlinkedPath(m_root, claim.directory), recursive: true);
        }
        _ = ProcessOwnedDirectory.RetireMetadataUnderOwnership(m_root, cancellationToken);
    }

    private static string GetRoot(string projectDirectory)
        => Path.Combine(Path.GetFullPath(projectDirectory), "Library", "Artifacts", "ScriptExecution");

    private static string ReadPackHash(string name)
    {
        if (name.Length != CONTENT_PREFIX.Length + 64 + CONTENT_SUFFIX.Length
            || !name.StartsWith(CONTENT_PREFIX, StringComparison.Ordinal)
            || !name.EndsWith(CONTENT_SUFFIX, StringComparison.Ordinal)
        ) {
            throw new InvalidDataException("The runtime content pack name does not declare its SHA-256 identity.");
        }
        return name[CONTENT_PREFIX.Length..^CONTENT_SUFFIX.Length];
    }

    private static void Validate(ScriptExecutionGeneration generation)
    {
        if (generation.revision is not { Length: 64 } || !generation.revision.All(char.IsAsciiHexDigit)
            || generation.directoryID == Guid.Empty
            || generation.artifacts is not { Count: > 0 and <= ARTIFACT_LIMIT }
            || generation.modules is null || generation.modules.Count > generation.artifacts.Count
        ) {
            throw new InvalidDataException("The script execution generation has an invalid closure.");
        }
        var knownArtifacts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string fingerprint) in generation.artifacts)
        {
            if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name
                || name.Contains('\\') || name.Contains(':') || name is "." or ".."
                || fingerprint is not { Length: 64 } || !fingerprint.All(char.IsAsciiHexDigit)
                || !knownArtifacts.Add(name)
            ) {
                throw new InvalidDataException("The script execution generation contains an invalid artifact.");
            }
        }
        if (generation.contentPack is string pack
            && (!generation.artifacts.TryGetValue(pack, out string? packFingerprint) || packFingerprint != ReadPackHash(pack))
        ) {
            throw new InvalidDataException("The runtime content pack does not match the verified artifact inventory.");
        }
        var modules = new HashSet<string>(StringComparer.Ordinal);
        foreach (ScriptExecutionModule module in generation.modules)
        {
            if (module is null || string.IsNullOrWhiteSpace(module.name)
                || module.preload is null || module.upstream is null || module.editorScopes is null
                || module.managedDependencies is null
                || !modules.Add(module.name) || !IsAssembly(module.primary) || !module.preload.All(IsAssembly)
            ) {
                throw new InvalidDataException("The script execution generation contains an invalid module graph.");
            }
        }
        if (generation.modules.Any(module => module.upstream.Any(name => name == module.name || !modules.Contains(name))))
        {
            throw new InvalidDataException("The script execution generation references an unknown or self-dependent module.");
        }

        bool IsAssembly(string file)
            => file is not null
               && Path.GetExtension(file).Equals(".dll", StringComparison.OrdinalIgnoreCase)
               && generation.artifacts.ContainsKey(file);
    }
}
