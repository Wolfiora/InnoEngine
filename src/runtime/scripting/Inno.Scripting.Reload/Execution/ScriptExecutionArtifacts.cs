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
    private readonly ProcessDirectoryStore m_directories = new();
    private readonly PathBoundary m_paths = new();

    private readonly Verifier m_verifier = new();
    private readonly string m_root;
    private readonly ScriptExecutionArtifacts m_owner;
    private readonly IDisposable m_compilation;
    private ScriptExecutionGeneration? m_generation;
    private string? m_directory;
    private string? m_recoveryDirectory;
    private int m_references = 1;
    private bool m_released;

    private ScriptExecutionArtifacts(ScriptExecutionArtifacts owner)
    {
        m_root = owner.m_root;
        m_compilation = owner.m_compilation;
        m_owner = owner;
    }

    internal ScriptExecutionArtifacts(
        string projectDirectory,
        ScriptCompilationResult compilation
    ) {
        m_root = m_verifier.GetRoot(projectDirectory);
        m_compilation = compilation.AcquireLease();
        m_owner = this;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (m_owner)
        {
            if (m_released)
            {
                return;
            }
            if (m_recoveryDirectory is string recovery)
            {
                m_directories.RetireForCurrentProcessAsync(recovery).AsTask().GetAwaiter().GetResult();
                m_recoveryDirectory = null;
            }
            if (m_owner.m_references == 1)
            {
                if (m_owner.m_directory is string directory)
                {
                    m_directories.RetireForCurrentProcessAsync(directory).AsTask().GetAwaiter().GetResult();
                    m_owner.m_directory = null;
                }
                m_compilation.Dispose();
            }
            m_owner.m_references--;
            m_released = true;
        }
    }

    // The session and each process hold independent references to the exact verified deployment.
    internal ScriptExecutionArtifacts Retain()
    {
        lock (m_owner)
        {
            ObjectDisposedException.ThrowIf(m_released, this);
            m_owner.m_references++;
            return new ScriptExecutionArtifacts(m_owner);
        }
    }

    internal async Task RestoreAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneSet snapshot,
        CancellationToken cancellationToken
    ) {
        ScriptExecutionGeneration generation = m_owner.m_generation
                                               ?? throw new InvalidOperationException("No verified deployment is available.");
        // A crashed module loader can leave generated files in its private directory.
        // Rebuild only the fingerprinted closure and have the fresh worker verify every byte.
        Guid directoryID = Guid.NewGuid();
        string path = await m_directories.CreateForProcessAsync(m_root, directoryID.ToString("N"), cancellationToken)
            .ConfigureAwait(false);
        m_recoveryDirectory = path;
        await DeployAsync(generation with { directoryID = directoryID }, m_owner.m_directory!, null, channel, cancellationToken)
            .ConfigureAwait(false);
        await snapshot.RestoreAsync(channel, cancellationToken).ConfigureAwait(false);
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
            string packHash = m_verifier.ReadPackHash(packName);
            var combined = new Dictionary<string, string>(fingerprints, StringComparer.Ordinal);
            combined.Add(packName, packHash);
            fingerprints = combined;
        }
        await m_directories.RetireExitedAsync(m_root, cancellationToken).ConfigureAwait(false);
        Guid directoryID = Guid.NewGuid();
        string path = await m_directories.CreateForProcessAsync(m_root, directoryID.ToString("N"), cancellationToken)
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
        await DeployAsync(generation, source, contentPackPath, channel, cancellationToken).ConfigureAwait(false);
        m_generation = generation;
    }

    private async Task DeployAsync(
        ScriptExecutionGeneration generation,
        string source,
        string? contentPackPath,
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        m_verifier.Validate(generation);
        string path = Path.Combine(m_root, generation.directoryID.ToString("N"));
        long remaining = BYTE_LIMIT;
        var buffer = new byte[COPY_BUFFER_SIZE];
        foreach (string file in generation.artifacts.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string input = contentPackPath is not null && file == generation.contentPack
                           ? m_paths.RequireUnlinkedPath(Path.GetDirectoryName(contentPackPath!)!, contentPackPath!)
                           : m_paths.RequireUnlinkedPath(source, Path.Combine(source, file));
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

    internal sealed class Verifier
    {
        private readonly ProcessDirectoryStore m_directories = new();
        private readonly PathBoundary m_paths = new();

        internal async Task<string> VerifyAsync(
            string projectDirectory,
            ScriptExecutionGeneration generation,
            CancellationToken cancellationToken
        ) {
            Validate(generation);
            string root = GetRoot(projectDirectory);
            string directory = Path.Combine(root, generation.directoryID.ToString("N"));
            m_directories.RegisterCurrentProcess(root, directory);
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
                string path = m_paths.RequireUnlinkedPath(directory, Path.Combine(directory, file));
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

        internal string GetRoot(string projectDirectory)
            => Path.Combine(Path.GetFullPath(projectDirectory), "Library", "Artifacts", "ScriptExecution");

        internal string ReadPackHash(string name)
        {
            if (name.Length != CONTENT_PREFIX.Length + 64 + CONTENT_SUFFIX.Length
                || !name.StartsWith(CONTENT_PREFIX, StringComparison.Ordinal)
                || !name.EndsWith(CONTENT_SUFFIX, StringComparison.Ordinal)
            ) {
                throw new InvalidDataException("The runtime content pack name does not declare its SHA-256 identity.");
            }
            return name[CONTENT_PREFIX.Length..^CONTENT_SUFFIX.Length];
        }

        internal void Validate(ScriptExecutionGeneration generation)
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
}
