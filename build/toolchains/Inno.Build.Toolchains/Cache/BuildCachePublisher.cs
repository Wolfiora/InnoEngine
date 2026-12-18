using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

/// <summary>
/// Records exact publisher-owned generations and coordinates them with bounded cache retirement.
/// </summary>
public sealed class BuildCachePublisher
{
    private readonly BuildCacheFileInventory m_buildCacheFileInventory = new();
    private readonly AtomicFile m_atomicFile = new();
    private readonly PathBoundary m_paths = new();
    private readonly string m_root;
    private readonly BuildCacheArtifactRole m_role;
    private readonly BuildCacheInventoryProgress? m_inventoryProgress;

    /// <summary>
    /// Creates a publisher for one absolute, non-overlapping cache boundary.
    /// </summary>
    /// <param name="directory">
    /// The cache root exclusively controlled by this publisher.
    /// </param>
    /// <param name="role">
    /// The lifetime declared for this publisher's completed entries.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The directory is blank or relative.
    /// </exception>
    public BuildCachePublisher(
        string directory,
        BuildCacheArtifactRole role
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new ArgumentException("A cache publisher requires an absolute root.", nameof(directory));
        }
        m_root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!Enum.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(nameof(role));
        }
        m_role = role;
    }

    internal BuildCachePublisher(
        string directory,
        BuildCacheArtifactRole role,
        BuildCacheInventoryProgress progress
    ) : this(directory, role)
    {
        m_inventoryProgress = progress;
    }

    /// <summary>
    /// Gets the declared lifecycle used by this publisher's inventory and maintenance registration.
    /// </summary>
    public BuildCacheArtifactRole role => m_role;

    /// <summary>
    /// Pins publisher activity until publication, reading handoff and current-root updates finish.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels this wait without disturbing other owners.
    /// </param>
    /// <returns>
    /// Caller-owned shared activity; dispose after the final artifact reading lease is acquired.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Acquisition was canceled.
    /// </exception>
    public async ValueTask<FileLease> AcquireUseAsync(CancellationToken cancellationToken = default)
    {
        string path = Path.Combine(m_root, "owner.lock");
        if (!File.Exists(path))
        {
            using (await FileLease.AcquireAsync(path, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false)) { }
        }
        return await FileLease.AcquireSharedAsync(path, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records a completed generation and optionally selects it as a protected current root.
    /// The caller must hold this publisher's activity lease and the artifact's producer or reading lease.
    /// </summary>
    /// <param name="directory">
    /// An existing artifact within this publisher's exact boundary.
    /// </param>
    /// <param name="leasePath">
    /// The persistent lease used by its producer and readers.
    /// </param>
    /// <param name="dependencies">
    /// Exact owned entries required while this generation is protected.
    /// </param>
    /// <param name="currentKey">
    /// A product/target/configuration root identity, or null for an unselected generation.
    /// </param>
    /// <param name="targetID">
    /// The producer's product target, or null for a shared host generation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before metadata selection.
    /// </param>
    /// <exception cref="IOException">
    /// An owned path escapes the boundary, crosses a directory link, or contains an invalid file link.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The completed generation is absent.
    /// </exception>
    /// <remarks>
    /// Reusable workspaces may contain compiler-created file aliases only when their complete link chain
    /// resolves to a regular file within the same workspace. Aliases are not counted as duplicate payloads.
    /// Immutable artifacts and process working directories reject all links.
    /// </remarks>
    public void Record(
        string directory,
        string leasePath,
        IReadOnlyList<string> dependencies,
        string? currentKey,
        string? targetID,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(dependencies);
        if (targetID is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetID);
        }
        BuildCacheCleanupPlan.RequireChild(m_root, directory);
        BuildCacheCleanupPlan.RequireChild(m_root, leasePath);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException(directory);
        }
        cancellationToken.ThrowIfCancellationRequested();
        string relative = Path.GetRelativePath(m_root, directory).Replace('\\', '/');
        long bytes = m_buildCacheFileInventory.Measure(directory, m_role, cancellationToken);
        var metadata = new Entry(
            relative,
            Path.GetRelativePath(m_root, leasePath),
            DateTime.UtcNow,
            dependencies.Select(Path.GetFullPath).ToArray(),
            bytes,
            targetID
        );
        m_atomicFile.WriteAllBytes(Path.Combine(m_root, Key(relative) + ".cache.json"), WriteEntry(metadata));
        if (currentKey is not null && m_role == BuildCacheArtifactRole.ImmutableArtifact)
        {
            string pointer = Path.Combine(m_root, Key(currentKey) + ".current");
            if (!File.Exists(pointer) || File.ReadAllText(pointer) != relative)
            {
                m_atomicFile.WriteAllBytes(pointer, Encoding.UTF8.GetBytes(relative));
            }
        }
    }

    /// <summary>
    /// Establishes an immutable artifact's ownership once, or confirms its unchanged registration without rewriting it.
    /// </summary>
    /// <param name="directory">
    /// The completed artifact within this publisher's exact boundary.
    /// </param>
    /// <param name="leasePath">
    /// The persistent artifact lease held by the caller alongside this publisher's activity lease.
    /// </param>
    /// <param name="dependencies">
    /// The exact dependency closure, in its original publication order.
    /// </param>
    /// <param name="targetID">
    /// The producer's explicit target, or null for shared host work.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels inspection or initial registration before publication.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// This publisher does not own immutable artifacts.
    /// </exception>
    /// <exception cref="IOException">
    /// Paths cross ownership boundaries or links, or payload files are unavailable.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Existing ownership metadata disagrees with the immutable publication.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Inspection or registration was canceled.
    /// </exception>
    /// <remarks>
    /// This confirms ownership, not content integrity. The producer must verify the immutable payload itself.
    /// Existing registration age is retained; use an active lease or a current generation dependency to protect
    /// consumers. This operation neither selects a current root nor records a new use time.
    /// </remarks>
    public void EnsureImmutableRegistration(
        string directory,
        string leasePath,
        IReadOnlyList<string> dependencies,
        string? targetID,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(dependencies);
        if (targetID is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetID);
        }
        if (m_role != BuildCacheArtifactRole.ImmutableArtifact)
        {
            throw new InvalidOperationException("Only immutable artifacts can retain publication registration.");
        }
        BuildCacheCleanupPlan.RequireChild(m_root, directory);
        BuildCacheCleanupPlan.RequireChild(m_root, leasePath);
        string relative = Path.GetRelativePath(m_root, directory).Replace('\\', '/');
        string record = m_paths.RequireUnlinkedPath(m_root, Path.Combine(m_root, Key(relative) + ".cache.json"));
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(record))
        {
            Record(directory, leasePath, dependencies, null, targetID, cancellationToken);
            return;
        }
        Entry previous = ReadEntry(record);
        long bytes = m_buildCacheFileInventory.Measure(directory, m_role, cancellationToken);
        if (previous.directory != relative
            || !BuildCacheInventory.PATH_COMPARER.Equals(m_paths.Resolve(m_root, previous.leasePath), Path.GetFullPath(leasePath))
            || !previous.dependencies.SequenceEqual(dependencies.Select(Path.GetFullPath), BuildCacheInventory.PATH_COMPARER)
            || previous.targetID != targetID || previous.bytes != bytes
        ) {
            throw new InvalidDataException("Immutable ownership differs from its completed publication registration.");
        }
    }

    /// <summary>
    /// Registers only explicitly recorded ownership, without discovering artifacts by extension or directory age.
    /// </summary>
    /// <param name="id">
    /// The unique publisher registration identity.
    /// </param>
    /// <returns>
    /// Borrowed inventory callbacks for this publisher's lifetime.
    /// </returns>
    public BuildCacheOwnerDescriptor Describe(string id)
        => new(id, m_root, Path.Combine(m_root, "owner.lock"), ReadArtifacts, ReadRoots, RetireMetadata);

    /// <summary>
    /// Records a reusable workspace before its first payload write while the caller holds activity and producer leases.
    /// Existing unregistered directories are rejected, rather than adopted by cleanup authority.
    /// </summary>
    /// <param name="directory">
    /// The new or previously registered workspace within this publisher root.
    /// </param>
    /// <param name="leasePath">
    /// The caller's persistent exclusive producer lease outside the workspace.
    /// </param>
    /// <param name="targetID">
    /// The explicit product target, or null for shared host work.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels registration before payload writes.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The publisher does not manage reusable workspaces or an existing directory has no current registration.
    /// </exception>
    /// <exception cref="IOException">
    /// The workspace escapes its boundary or ownership cannot be written.
    /// </exception>
    public void BeginWorkingDirectory(
        string directory,
        string leasePath,
        string? targetID,
        CancellationToken cancellationToken = default
    ) {
        if (m_role != BuildCacheArtifactRole.ReusableWorkspace)
        {
            throw new InvalidOperationException("Working registration requires a reusable workspace publisher.");
        }
        BuildCacheCleanupPlan.RequireChild(m_root, directory);
        BuildCacheCleanupPlan.RequireChild(m_root, leasePath);
        cancellationToken.ThrowIfCancellationRequested();
        string relative = Path.GetRelativePath(m_root, directory).Replace('\\', '/');
        string record = Path.Combine(m_root, Key(relative) + ".cache.json");
        if (Directory.Exists(directory) && !File.Exists(record))
        {
            throw new InvalidOperationException($"An existing unregistered workspace cannot be adopted: '{directory}'.");
        }
        if (File.Exists(record) && ReadEntry(record).directory != relative)
        {
            throw new InvalidDataException("Working ownership has an inconsistent directory identity.");
        }
        m_atomicFile.WriteAllBytes(
            record,
            WriteEntry(new Entry(relative, Path.GetRelativePath(m_root, leasePath).Replace('\\', '/'), DateTime.UtcNow, [], 0, targetID))
        );
        Directory.CreateDirectory(directory);
    }

    /// <summary>
    /// Registers a process-owned loader directory and its dependencies before returning it to a loader.
    /// Retirement preserves the directory until every recorded process has exited.
    /// Repeated registrations retain the complete dependency closure of that process-owned operation.
    /// </summary>
    /// <param name="directory">
    /// The completed directory within this publisher's boundary.
    /// </param>
    /// <param name="leasePath">
    /// The persistent producer and retirement lease outside the directory.
    /// </param>
    /// <param name="dependencies">
    /// Owned generations and workspaces required throughout this process-owned operation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels ownership acquisition before the process claim is recorded.
    /// </param>
    /// <exception cref="IOException">
    /// The directory escapes ownership or its registration cannot be written.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Ownership acquisition was canceled.
    /// </exception>
    public void RecordProcessUse(
        string directory,
        string leasePath,
        IReadOnlyList<string> dependencies,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(dependencies);
        using FileLease activity = AcquireUseAsync(cancellationToken).AsTask().GetAwaiter().GetResult();
        BuildCacheCleanupPlan.RequireChild(m_root, directory);
        BuildCacheCleanupPlan.RequireChild(m_root, leasePath);
        using FileLease writing = FileLease.AcquireAsync(leasePath, TimeSpan.FromSeconds(30), cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        string relative = Path.GetRelativePath(m_root, directory).Replace('\\', '/');
        string record = Path.Combine(m_root, Key(relative) + ".cache.json");
        string[] retained = [];
        if (File.Exists(record))
        {
            Entry previous = ReadEntry(record);
            if (previous.directory != relative
                || !BuildCacheInventory.PATH_COMPARER.Equals(m_paths.Resolve(m_root, previous.leasePath), Path.GetFullPath(leasePath))
            ) {
                throw new InvalidDataException("Process ownership has an inconsistent directory or lease identity.");
            }
            retained = previous.dependencies;
        }
        string[] closure = retained.Concat(dependencies.Select(Path.GetFullPath))
            .Distinct(BuildCacheInventory.PATH_COMPARER)
            .ToArray();
        string owners = Path.Combine(directory, "owners");
        Directory.CreateDirectory(owners);
        ProcessOwnerStamp stamp = ProcessOwnerStamp.CaptureCurrent();
        string process = stamp.processId.ToString(CultureInfo.InvariantCulture);
        m_atomicFile.WriteAllBytes(Path.Combine(owners, process + ".pid"), JsonSerializer.SerializeToUtf8Bytes(stamp));
        Record(directory, leasePath, closure, null, null, cancellationToken);
    }

    /// <summary>
    /// Reclaims a small batch of exited private loaders without inventorying shared artifacts.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels before another directory is removed.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// This publisher does not manage private process directories.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// An ownership record does not identify its exact directory and lease.
    /// </exception>
    /// <remarks>
    /// Only for terminal process directories that no other artifact depends on. A loader may retain
    /// shared dependencies, but this operation never follows them. A busy publisher defers the batch.
    /// </remarks>
    public void RetireExitedLoaders(CancellationToken cancellationToken = default)
    {
        if (m_role != BuildCacheArtifactRole.ProcessWorkingDirectory)
        {
            throw new InvalidOperationException("Only private process directories can retire independently.");
        }
        if (!Directory.Exists(m_root))
        {
            return;
        }
        try
        {
            using FileLease owner = FileLease.AcquireAsync(
                m_paths.RequireUnlinkedPath(m_root, Path.Combine(m_root, "owner.lock")),
                TimeSpan.Zero,
                cancellationToken
            ).AsTask().GetAwaiter().GetResult();
            // Each registration creates at most one directory per root. Allow a small surplus
            // to drain interrupted builds without making the cost proportional to the backlog.
            int remaining = 3;
            foreach (string record in Directory.EnumerateFiles(m_root, "*.json").Take(24))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (TryRetireLoader(record, cancellationToken) && --remaining == 0)
                    {
                        break;
                    }
                }
                catch (TimeoutException)
                {
                    // A reader owns this leaf. Other exited operations are independent.
                }
            }
        }
        catch (TimeoutException)
        {
            // Publication takes precedence over opportunistic retirement.
        }
    }

    /// <summary>
    /// Registers an exact cache index and the publication directories required to keep it useful.
    /// </summary>
    /// <param name="path">
    /// The producer-owned index file within this publisher root.
    /// </param>
    /// <param name="dependencies">
    /// Exact publication roots; missing dependencies make the index retireable.
    /// </param>
    /// <remarks>
    /// The caller must hold this publisher's shared activity gate through the index write and registration.
    /// </remarks>
    public void RecordIndex(
        string path,
        IReadOnlyList<string> dependencies
    ) {
        BuildCacheCleanupPlan.RequireChild(m_root, path);
        foreach (string dependency in dependencies)
        {
            BuildCacheCleanupPlan.RequireChild(m_root, dependency);
        }
        string relative = Path.GetRelativePath(m_root, path).Replace('\\', '/');
        m_atomicFile.WriteAllBytes(
            Path.Combine(m_root, Key(relative) + ".metadata.json"),
            JsonSerializer.SerializeToUtf8Bytes(new Index(relative, dependencies.ToArray()))
        );
    }

    private bool TryRetireLoader(
        string record,
        CancellationToken cancellationToken
    ) {
        if (record.EndsWith(".work.json", StringComparison.Ordinal))
        {
            // A bootstrap worker can exit before the publisher has registered its payload.
            return File.Exists(record) && !File.Exists(record[..^".work.json".Length] + ".cache.json")
                   && ProcessOwnedDirectory.TryRetireExitedUnderOwnership(m_root, record, cancellationToken);
        }
        if (!record.EndsWith(".cache.json", StringComparison.Ordinal))
        {
            return false;
        }
        Entry entry = ReadEntry(m_paths.RequireUnlinkedPath(m_root, record));
        if (!Guid.TryParseExact(entry.directory, "N", out _) || entry.leasePath != entry.directory + ".lock"
            || Path.GetFileName(record) != Key(entry.directory) + ".cache.json"
        ) {
            throw new InvalidDataException("Invalid private loader identity.");
        }
        string directory = m_paths.RequireUnlinkedPath(m_root, m_paths.Resolve(m_root, entry.directory));
        string leaf = m_paths.RequireUnlinkedPath(m_root, m_paths.Resolve(m_root, entry.leasePath));
        using (FileLease.AcquireAsync(leaf, TimeSpan.Zero, cancellationToken).AsTask().GetAwaiter().GetResult())
        {
            if (Directory.Exists(directory))
            {
                string owners = m_paths.RequireUnlinkedPath(m_root, Path.Combine(directory, "owners"));
                if (!Directory.Exists(owners))
                {
                    return false;
                }
                string[] markers = m_paths.EnumerateFiles(owners).Where(static file => Path.GetExtension(file) == ".pid").ToArray();
                if (markers.Length == 0 || markers.Any(IsProcessAlive))
                {
                    return false;
                }
            }
            string claim = Path.Combine(m_root, Key(entry.directory) + ".work.json");
            if (File.Exists(claim))
            {
                if (!ProcessOwnedDirectory.TryRetireExitedUnderOwnership(m_root, claim, cancellationToken))
                {
                    return false;
                }
            }
            else if (Directory.Exists(directory))
            {
                _ = m_buildCacheFileInventory.Measure(directory, m_role, cancellationToken);
                Directory.Delete(directory, recursive: true);
            }
        }
        File.Delete(leaf);
        File.Delete(record);
        return true;
    }

    private void RetireMetadata(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(m_root))
        {
            return;
        }
        HashSet<string> currents = ReadRoots(cancellationToken).ToHashSet(BuildCacheInventory.PATH_COMPARER);
        foreach (string pointer in m_role == BuildCacheArtifactRole.ImmutableArtifact
                                   ? Directory.EnumerateFiles(m_root, "*.current")
                                   : []
        ) {
            string selected = m_paths.Resolve(m_root, File.ReadAllText(m_paths.RequireUnlinkedPath(m_root, pointer)));
            if (!Directory.Exists(selected))
            {
                throw new InvalidDataException($"Current cache publication is missing: '{selected}'.");
            }
        }
        foreach (string record in Directory.EnumerateFiles(m_root, "*.cache.json").Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Entry entry = ReadEntry(m_paths.RequireUnlinkedPath(m_root, record));
            if (Path.GetFileName(record) != Key(entry.directory) + ".cache.json")
            {
                throw new InvalidDataException("Cache metadata has an inconsistent owner identity.");
            }
            string directory = m_paths.Resolve(m_root, entry.directory);
            string leaf = m_paths.Resolve(m_root, entry.leasePath);
            if (Directory.Exists(directory) || currents.Contains(directory))
            {
                continue;
            }
            m_paths.RequireUnlinkedPath(m_root, leaf);
            using (FileLease.AcquireAsync(leaf, TimeSpan.Zero, cancellationToken).AsTask().GetAwaiter().GetResult()) { }
            File.Delete(leaf);
            // Keep explicit retirement authority until unlinking the leaf succeeds.
            File.Delete(record);
        }
        foreach (string record in Directory.EnumerateFiles(m_root, "*.metadata.json").Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Index index = JsonSerializer.Deserialize<Index>(File.ReadAllBytes(m_paths.RequireUnlinkedPath(m_root, record)))
                          ?? throw new InvalidDataException("Cache index ownership is incomplete.");
            if (index.dependencies is null
                || index.dependencies.Length == 0
                || Path.GetFileName(record) != Key(index.path) + ".metadata.json"
            ) {
                throw new InvalidDataException("Cache index ownership is inconsistent.");
            }
            string path = m_paths.Resolve(m_root, index.path);
            BuildCacheCleanupPlan.RequireChild(m_root, path);
            foreach (string dependency in index.dependencies)
            {
                BuildCacheCleanupPlan.RequireChild(m_root, dependency);
            }
            if (index.dependencies.All(Directory.Exists))
            {
                continue;
            }
            File.Delete(path);
            File.Delete(record);
        }
        ProcessOwnedDirectory.RetireMetadataUnderOwnership(m_root, cancellationToken);
    }

    private IReadOnlyList<BuildCacheArtifactDescriptor> ReadArtifacts(CancellationToken cancellationToken)
    {
        List<BuildCacheArtifactDescriptor> result = [];
        if (!Directory.Exists(m_root))
        {
            return result;
        }
        foreach (string path in Directory.EnumerateFiles(m_root, "*.cache.json").Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            m_paths.RequireUnlinkedPath(m_root, path);
            Entry entry = ReadEntry(path);
            string directory = m_paths.Resolve(m_root, entry.directory);
            string lease = m_paths.Resolve(m_root, entry.leasePath);
            if (Path.GetFileName(path) != Key(entry.directory) + ".cache.json")
            {
                throw new InvalidDataException("Cache ownership metadata does not match its identity.");
            }
            if (!Directory.Exists(directory))
            {
                continue;
            }
            // Completed workspaces are measured by their sole writer. An unfinished registration
            // has zero bytes and must be inspected; this metadata never validates Native contents.
            long bytes = m_role == BuildCacheArtifactRole.ImmutableArtifact
                         || m_role == BuildCacheArtifactRole.ReusableWorkspace && entry.bytes > 0
                         ? entry.bytes
                         : m_inventoryProgress?.Measure(directory, path, lease, m_role, cancellationToken)
                           ?? m_buildCacheFileInventory.Measure(directory, m_role, cancellationToken);
            result.Add(
                new BuildCacheArtifactDescriptor(directory, lease, entry.targetID, bytes, entry.lastUseUtc, entry.dependencies, m_role)
            );
        }
        foreach (ProcessOwnedDirectoryDescriptor working in ProcessOwnedDirectory.ReadClaims(m_root, cancellationToken))
        {
            if (result.Any(entry => BuildCacheInventory.PATH_COMPARER.Equals(entry.directory, working.directory)))
            {
                continue;
            }
            string metadata = Path.Combine(m_root, Key(Path.GetRelativePath(m_root, working.directory)) + ".work.json");
            long bytes = working.ownerState == ProcessOwnerState.Exited && m_inventoryProgress is not null
                         ? m_inventoryProgress.Measure(
                             working.directory,
                             metadata,
                             working.leasePath,
                             BuildCacheArtifactRole.ProcessWorkingDirectory,
                             cancellationToken
                         )
                         : m_buildCacheFileInventory.Measure(
                             working.directory,
                             BuildCacheArtifactRole.ProcessWorkingDirectory,
                             cancellationToken
                         );
            result.Add(
                new BuildCacheArtifactDescriptor(
                    working.directory,
                    working.leasePath,
                    null,
                    bytes,
                    Directory.GetLastWriteTimeUtc(working.directory),
                    [],
                    BuildCacheArtifactRole.ProcessWorkingDirectory
                )
            );
        }
        return result;
    }

    private IReadOnlyList<string> ReadRoots(CancellationToken cancellationToken)
    {
        List<string> result = [];
        if (!Directory.Exists(m_root))
        {
            return result;
        }
        foreach (string path in m_role == BuildCacheArtifactRole.ImmutableArtifact
                                ? Directory.EnumerateFiles(m_root, "*.current").Order(StringComparer.Ordinal)
                                : Enumerable.Empty<string>()
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            m_paths.RequireUnlinkedPath(m_root, path);
            result.Add(m_paths.Resolve(m_root, File.ReadAllText(path)));
        }
        foreach (string path in Directory.EnumerateFiles(m_root, "*.cache.json").Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            m_paths.RequireUnlinkedPath(m_root, path);
            Entry entry = ReadEntry(path);
            string directory = m_paths.Resolve(m_root, entry.directory);
            string owners = Path.Combine(directory, "owners");
            if (m_role != BuildCacheArtifactRole.ReusableWorkspace && Directory.Exists(owners) && m_paths.EnumerateFiles(owners)
                .Where(static file => Path.GetExtension(file) == ".pid")
                .Any(IsProcessAlive)
            ) {
                result.Add(directory);
            }
        }
        foreach (ProcessOwnedDirectoryDescriptor working in ProcessOwnedDirectory.ReadClaims(m_root, cancellationToken))
        {
            if (working.ownerState != ProcessOwnerState.Exited)
            {
                result.Add(working.directory);
            }
        }
        return result;
    }

    private static string Key(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static byte[] WriteEntry(Entry entry)
    {
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WriteString("directory", entry.directory);
            writer.WriteString("leasePath", entry.leasePath);
            writer.WriteString("lastUseUtc", entry.lastUseUtc);
            writer.WriteNumber("bytes", entry.bytes);
            writer.WriteString("targetId", entry.targetID);
            writer.WriteStartArray("dependencies");
            foreach (string dependency in entry.dependencies)
            {
                writer.WriteStringValue(dependency);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return output.ToArray();
    }

    private static Entry ReadEntry(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        if (!root.EnumerateObject()
            .Select(static property => property.Name)
            .Order(StringComparer.Ordinal)
            .SequenceEqual(new[] { "bytes", "dependencies", "directory", "lastUseUtc", "leasePath", "targetId" }, StringComparer.Ordinal)
        ) {
            throw new InvalidDataException("Cache ownership requires one complete current record.");
        }
        long bytes = root.GetProperty("bytes").GetInt64();
        if (bytes < 0)
        {
            throw new InvalidDataException("Recorded cache size cannot be negative.");
        }
        return new(
            root.GetProperty("directory").GetString()!,
            root.GetProperty("leasePath").GetString()!,
            root.GetProperty("lastUseUtc").GetDateTime(),
            root.GetProperty("dependencies")
                .EnumerateArray()
                .Select(static dependency => dependency.GetString()!)
                .ToArray(),
            bytes,
            root.GetProperty("targetId").GetString()
        );
    }

    private static bool IsProcessAlive(string marker)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(marker));
            JsonElement root = document.RootElement;
            if (!root.EnumerateObject()
                .Select(static property => property.Name)
                .Order(StringComparer.Ordinal)
                .SequenceEqual(new[] { "processId", "startedUtcTicks" }, StringComparer.Ordinal)
            ) {
                return true;
            }
            var stamp = new ProcessOwnerStamp(
                root.GetProperty("processId").GetInt32(),
                root.GetProperty("startedUtcTicks").GetInt64()
            );
            return stamp.Query() != ProcessOwnerState.Exited;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException
                                          or IOException or UnauthorizedAccessException or FormatException or OverflowException)
        {
            return true;
        }
    }

    private sealed record Index(
        string path,
        string[] dependencies
    );

    private sealed record Entry(
        string directory,
        string leasePath,
        DateTime lastUseUtc,
        string[] dependencies,
        long bytes,
        string? targetID
    );
}
