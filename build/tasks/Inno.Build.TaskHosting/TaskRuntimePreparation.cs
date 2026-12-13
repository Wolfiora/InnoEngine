using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.TaskHosting;

internal sealed class TaskRuntimePreparation
{
    internal ITaskItem[]? ReadRequest(
        string cache,
        string request,
        string load,
        CancellationToken cancellationToken
    ) {
        var paths = new PathBoundary();
        var leases = new FileLeaseSource();
        var publisher = new BuildCachePublisher(cache, BuildCacheArtifactRole.ImmutableArtifact);
        using FileLease activity = publisher.AcquireUseAsync(cancellationToken).AsTask().GetAwaiter().GetResult();
        string index = Path.Combine(cache, request + ".request.json");
        if (!File.Exists(index))
        {
            return null;
        }
        RuntimeFile[] files;
        try
        {
            files = JsonSerializer.Deserialize<RuntimeFile[]>(File.ReadAllBytes(index)) ?? [];
            ITaskItem[] declared = CreateOutputs(files);
            files = FreezeFiles(declared);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException)
        {
            return null;
        }
        if (files.Length == 0)
        {
            return null;
        }
        string assembly = files.Single(static file => file.relative == "Inno.Build.Tasks.dll").source;
        string runtime = Path.GetDirectoryName(assembly)!;
        string publication = Path.GetDirectoryName(runtime)!;
        paths.RequireUnlinkedPath(cache, publication);
        if (Path.GetRelativePath(cache, publication) != Fingerprint(files)
            || files.Any(file => file.source != paths.Resolve(runtime, file.relative))
        ) {
            return null;
        }
        using FileLease reading = leases.AcquireSharedAsync(publication + ".lock", TimeSpan.FromSeconds(30), cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        if (!IsComplete(runtime, files, cancellationToken))
        {
            return null;
        }
        RegisterReader(load, assembly);
        return CreateOutputs(files);
    }

    internal void RecordRequest(
        string cache,
        string request,
        ITaskItem[] outputs
    ) {
        var atomicFile = new AtomicFile();
        var publisher = new BuildCachePublisher(cache, BuildCacheArtifactRole.ImmutableArtifact);
        using FileLease activity = publisher.AcquireUseAsync().AsTask().GetAwaiter().GetResult();
        RuntimeFile[] files = FreezeFiles(outputs);
        string path = Path.Combine(cache, request + ".request.json");
        atomicFile.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(files));
        publisher.RecordIndex(
            path,
            files.Select(static file => Path.GetDirectoryName(Path.GetDirectoryName(file.source)!)!)
                .Distinct(StringComparer.Ordinal)
                .ToArray()
        );
    }

    internal string Fingerprint(IReadOnlyList<RuntimeFile> files)
        => Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(string.Join('\n', files.Select(static file => file.relative + "|" + file.hash)))
            )
        );

    internal ITaskItem[] Publish(
        string cache,
        ITaskItem[] inputs,
        TaskRuntimeBuildScope scope,
        string load,
        CancellationToken cancellationToken
    ) {
        var leases = new FileLeaseSource();
        RuntimeFile[] files = FreezeFiles(inputs);
        string fingerprint = Fingerprint(files);
        string destination = Path.Combine(cache, fingerprint);
        var publisher = new BuildCachePublisher(cache, BuildCacheArtifactRole.ImmutableArtifact);
        using FileLease activity = publisher.AcquireUseAsync(cancellationToken).AsTask().GetAwaiter().GetResult();
        using FileLease lease = leases.AcquireAsync(destination + ".lock", Timeout.InfiniteTimeSpan, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        ValidateSources(files, cancellationToken);
        if (!IsComplete(Path.Combine(destination, "Runtime"), files, cancellationToken))
        {
            PublishCandidate(destination, files, cancellationToken);
        }
        ValidateSources(files, cancellationToken);
        ITaskItem[] output = files.Select(file =>
        {
            var item = new TaskItem(Path.Combine(destination, "Runtime", file.relative));
            item.SetMetadata("RelativePath", file.relative);
            item.SetMetadata("FileHash", file.hash);
            return (ITaskItem)item;
        }).ToArray();
        publisher.Record(destination, destination + ".lock", [], null, null, cancellationToken);
        RegisterReader(load, Path.Combine(destination, "Runtime", "Inno.Build.Tasks.dll"));
        scope.Register("publication:" + cache + "/" + fingerprint, output);
        return output;
    }

    internal RuntimeFile[] FreezeFiles(ITaskItem[] inputFiles)
    {
        if (inputFiles.Length == 0)
        {
            throw new InvalidDataException("The task runtime closure is empty.");
        }
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RuntimeFile[] files = inputFiles.Select(item =>
        {
            string relative = item.GetMetadata("RelativePath").Replace('\\', '/');
            string hash = item.GetMetadata("FileHash").ToUpperInvariant();
            if (relative.Length == 0 || relative.Split('/').Any(static segment => segment is "" or "." or "..")
                || relative.Contains(':') || !paths.Add(relative)
                || hash.Length != 64 || hash.Any(static character => !Uri.IsHexDigit(character))
            ) {
                throw new InvalidDataException("A runtime input has an invalid path, hash or duplicate identity.");
            }
            return new RuntimeFile(RequireAbsolute(item.ItemSpec), relative, hash);
        }).OrderBy(static file => file.relative, StringComparer.Ordinal).ToArray();
        if (!paths.Contains("Inno.Build.Tasks.dll"))
        {
            throw new InvalidDataException("The task runtime closure has no task assembly.");
        }
        return files;
    }

    internal string RequireAbsolute(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Task host locations must be absolute.", nameof(path));
        }
        return Path.GetFullPath(path);
    }

    internal void ValidateSources(
        IReadOnlyList<RuntimeFile> files,
        CancellationToken cancellationToken
    ) {
        foreach (RuntimeFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Hash(file.source) != file.hash)
            {
                throw new InvalidDataException($"Task runtime input changed after selection: {file.source}");
            }
        }
    }

    internal bool IsComplete(
        string runtime,
        IReadOnlyList<RuntimeFile> files,
        CancellationToken cancellationToken
    ) {
        var paths = new PathBoundary();
        if (!Directory.Exists(runtime))
        {
            return false;
        }
        string[] actual = paths.EnumerateFiles(runtime)
            .Select(path => Path.GetRelativePath(runtime, path).Replace('\\', '/'))
            .ToArray();
        if (!actual.ToHashSet(StringComparer.Ordinal).SetEquals(files.Select(static file => file.relative)))
        {
            return false;
        }
        foreach (RuntimeFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Hash(paths.Resolve(runtime, file.relative)) != file.hash)
            {
                return false;
            }
        }
        return true;
    }

    internal void PublishCandidate(
        string destination,
        IReadOnlyList<RuntimeFile> files,
        CancellationToken cancellationToken
    ) {
        var directories = new ProcessDirectoryStore();
        var paths = new PathBoundary();
        var atomicDirectory = new AtomicDirectory();
        using ProcessOwnedDirectory candidateOwner = directories.CreateAsync(Path.GetDirectoryName(destination)!, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        string staging = candidateOwner.directory;
        string runtime = Path.Combine(staging, "Runtime");
        try
        {
            foreach (RuntimeFile file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string output = paths.Resolve(runtime, file.relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.Copy(file.source, output);
            }
            if (!IsComplete(runtime, files, cancellationToken))
            {
                throw new InvalidDataException("The copied task runtime did not match its selected closure.");
            }
            ValidateSources(files, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                atomicDirectory.Install(staging, destination);
            }
            catch (DirectoryCleanupException cleanupFailure)
            {
                Console.Error.WriteLine(cleanupFailure.Message);
            }
        }
        finally
        {
            candidateOwner.Dispose();
        }
    }

    internal string Hash(string path)
    {
        using FileStream input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    internal void RegisterWorkspaceReader(
        string load,
        string workspace,
        CancellationToken cancellationToken
    ) {
        string operation = Path.GetDirectoryName(load)!;
        new BuildCachePublisher(Path.GetDirectoryName(operation)!, BuildCacheArtifactRole.ProcessWorkingDirectory)
            .RecordProcessUse(operation, operation + ".lock", [workspace], cancellationToken);
    }

    internal void RegisterReader(
        string load,
        string assembly
    ) {
        var atomicFile = new AtomicFile();
        RegisterProcessOwner(load);
        Directory.CreateDirectory(load);
        atomicFile.WriteAllBytes(Path.Combine(load, "source-host.txt"), Encoding.UTF8.GetBytes(assembly));
        string operation = Path.GetDirectoryName(load)!;
        string root = Path.GetDirectoryName(operation)!;
        string host = Path.GetDirectoryName(Path.GetDirectoryName(assembly))!;
        var hostPublisher = new BuildCachePublisher(Path.GetDirectoryName(host)!, BuildCacheArtifactRole.ImmutableArtifact);
        using FileLease activity = hostPublisher.AcquireUseAsync().AsTask().GetAwaiter().GetResult();
        new BuildCachePublisher(
            root,
            BuildCacheArtifactRole.ProcessWorkingDirectory
        ).RecordProcessUse(operation, operation + ".lock", [host]);
    }

    internal void RegisterProcessOwner(string directory)
    {
        string operation = Path.GetDirectoryName(directory)!;
        new BuildCachePublisher(
            Path.GetDirectoryName(operation)!,
            BuildCacheArtifactRole.ProcessWorkingDirectory
        ).RecordProcessUse(operation, operation + ".lock", []);
    }

    private ITaskItem[] CreateOutputs(IReadOnlyList<RuntimeFile> files)
        => files.Select(file =>
        {
            var item = new TaskItem(file.source);
            item.SetMetadata("RelativePath", file.relative);
            item.SetMetadata("FileHash", file.hash);
            return (ITaskItem)item;
        }).ToArray();

    internal sealed record RuntimeFile(
        string source,
        string relative,
        string hash
    );
}
