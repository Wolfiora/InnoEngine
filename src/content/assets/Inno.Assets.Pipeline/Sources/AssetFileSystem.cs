using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Inno.Assets;
using Inno.Core.Collections;
using Inno.Core.Identity;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Indexed asset source filesystem model backed by <see cref="AssetWatcher"/>.
/// </summary>
public sealed class AssetFileSystem : IDisposable
{
    private readonly AssetSample m_assetSample = new();
    private readonly IndexedObjectStore<AssetFileEntry> m_entries = new();
    private readonly IdentityAllocator m_identities;
    private readonly IndexedObjectKey<string> m_pathKey;
    private readonly IndexedObjectKey<string> m_parentPathKey;
    private readonly IndexedObjectKey<bool> m_isDirectoryKey;
    private readonly IndexedObjectKey<string> m_extensionKey;
    private readonly Lock m_sync = new();
    private readonly AssetWatcher m_watcher;
    private readonly AssetSourcePolicy m_sourcePolicy;
    private readonly IReadOnlyDictionary<AssetSourceID, AssetSourceMount> m_mounts;
    private readonly Func<AssetPath, Guid?>? m_persistentIdentityResolver;
    private bool m_identitiesActive;
    private bool m_refreshRequired;
    private bool m_disposed;

    /// <summary>
    /// Creates an indexed source file system.
    /// </summary>
    /// <param name="assetRoot">
    /// The absolute source root.
    /// </param>
    /// <param name="autoStart">
    /// Whether file watching should start immediately.
    /// </param>
    /// <param name="flushDelayMs">
    /// The watcher batch delay in milliseconds.
    /// </param>
    /// <param name="sourcePolicy">
    /// The source filtering policy, or <see langword="null"/> for defaults.
    /// </param>
    public AssetFileSystem(
        string assetRoot,
        bool autoStart = true,
        int flushDelayMs = 80,
        AssetSourcePolicy? sourcePolicy = null
    ) : this(
        [new AssetSourceMount(AssetSourceID.project, assetRoot, isReadOnly: false)],
        autoStart,
        flushDelayMs,
        sourcePolicy,
        requireWritableProject: true,
        identities: new IdentityAllocator(),
        persistentIdentityResolver: null,
        activateIdentities: true
    ) {}

    /// <summary>
    /// Creates an indexed file system over isolated source mounts.
    /// </summary>
    /// <param name="mounts">
    /// Complete source mount snapshot.
    /// </param>
    /// <param name="autoStart">
    /// Whether writable project source watching starts immediately.
    /// </param>
    /// <param name="flushDelayMs">
    /// Watcher batch delay in milliseconds.
    /// </param>
    /// <param name="sourcePolicy">
    /// Source filtering policy, or <see langword="null"/> for defaults.
    /// </param>
    /// <param name="requireWritableProject">
    /// Whether the project mount must support authoring mutations. Runtime catalogs may set this to
    /// <see langword="false"/> when every mounted identity directory is read-only.
    /// </param>
    public AssetFileSystem(
        IReadOnlyList<AssetSourceMount> mounts,
        bool autoStart = true,
        int flushDelayMs = 80,
        AssetSourcePolicy? sourcePolicy = null,
        bool requireWritableProject = true
    ) : this(
        mounts,
        autoStart,
        flushDelayMs,
        sourcePolicy,
        requireWritableProject,
        identities: new IdentityAllocator(),
        persistentIdentityResolver: null,
        activateIdentities: true
    ) {}

    internal AssetFileSystem(
        IReadOnlyList<AssetSourceMount> mounts,
        bool autoStart,
        int flushDelayMs,
        AssetSourcePolicy? sourcePolicy,
        bool requireWritableProject,
        IdentityAllocator identities,
        Func<AssetPath, Guid?>? persistentIdentityResolver,
        bool activateIdentities
    ) {
        ArgumentNullException.ThrowIfNull(mounts);
        ArgumentNullException.ThrowIfNull(identities);
        if (mounts.Count == 0)
        {
            throw new ArgumentException("At least one asset source mount is required.", nameof(mounts));
        }
        Dictionary<AssetSourceID, AssetSourceMount> byID = mounts.ToDictionary(static mount => mount.id);
        if (byID.Count != mounts.Count)
        {
            throw new ArgumentException("Asset source mount IDs must be unique.", nameof(mounts));
        }
        if (!byID.TryGetValue(AssetSourceID.project, out AssetSourceMount? project)
            || project.isReadOnly && requireWritableProject
        ) {
            throw new ArgumentException(
                requireWritableProject
                ? "A writable project asset source mount is required."
                : "A project asset source mount is required.",
                nameof(mounts)
            );
        }
        if (project.isReadOnly && autoStart)
        {
            throw new ArgumentException("A read-only project source cannot be watched for authoring changes.", nameof(autoStart));
        }

        this.assetRoot = project.rootPath;
        m_identities = identities;
        m_mounts = byID;
        m_persistentIdentityResolver = persistentIdentityResolver;
        m_identitiesActive = activateIdentities;
        foreach (AssetSourceMount mount in mounts)
        {
            Directory.CreateDirectory(mount.rootPath);
        }
        m_sourcePolicy = sourcePolicy ?? AssetSourcePolicy.defaultPolicy;

        m_pathKey = m_entries.DefineKey<string>("filesystem.path", IndexedObjectKeyFlags.Unique);
        m_parentPathKey = m_entries.DefineKey<string>("filesystem.parent");
        m_isDirectoryKey = m_entries.DefineKey<bool>("filesystem.dir");
        m_extensionKey = m_entries.DefineKey<string>("filesystem.ext");

        Refresh();

        m_watcher = new AssetWatcher(assetRoot, flushDelayMs);
        if (autoStart)
        {
            m_watcher.Start();
        }
    }

    /// <summary>
    /// Gets the absolute source asset root.
    /// </summary>
    public string assetRoot { get; }

    /// <summary>
    /// Gets whether source file watching is active.
    /// </summary>
    public bool isWatching => m_watcher.isWatching;

    /// <summary>
    /// Starts source file watching.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_refreshRequired = true;
        m_watcher.Start();
    }

    /// <summary>
    /// Stops source file watching.
    /// </summary>
    public void Stop()
    {
        if (m_disposed)
        {
            return;
        }

        m_watcher.Stop();
    }

    /// <summary>
    /// Reconciles a complete source snapshot while preserving unchanged entry identities.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The source filesystem has been disposed.
    /// </exception>
    /// <exception cref="IOException">
    /// Source enumeration fails; the previous complete index and its identities remain active.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// A source directory cannot be read; the previous complete index remains active.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Multiple source paths claim the same persistent entry identity.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A new entry identity cannot be registered; the previous index remains active.
    /// </exception>
    public void Refresh()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        lock (m_sync)
        {
            List<SourceEntry> candidate = CollectEntries();
            AssetFileEntry[] previous = m_entries.All().ToArray();
            Dictionary<Guid, AssetFileEntry> existing = previous.ToDictionary(static entry => entry.identity.persistentID);
            if (candidate.Count == existing.Count && candidate.TrueForAll(
                source => (
                    existing.TryGetValue(source.persistentID, out AssetFileEntry? entry)
                    && entry.assetPath == source.path
                    && entry.isDirectory == source.isDirectory
                    && entry.isReadOnly == source.isReadOnly
                )
            )) {
                return;
            }
            var prepared = new List<(SourceEntry source, AssetFileEntry entry)>(candidate.Count);
            List<AssetFileEntry> registered = [];
            try
            {
                foreach (SourceEntry source in candidate)
                {
                    if (!existing.TryGetValue(source.persistentID, out AssetFileEntry? entry))
                    {
                        entry = new AssetFileEntry();
                        if (m_identitiesActive)
                        {
                            if (!m_identities.Register(entry, source.persistentID))
                            {
                                throw new InvalidOperationException($"Asset source entry '{source.path}' could not acquire its identity.");
                            }
                            registered.Add(entry);
                        }
                        else
                        {
                            m_identities.InitializePersistentIdentity(entry, source.persistentID);
                        }
                    }
                    prepared.Add((source, entry));
                }
            }
            catch
            {
                foreach (AssetFileEntry entry in registered)
                {
                    _ = m_identities.Unregister(entry);
                }
                throw;
            }
            m_entries.RemoveAll();
            foreach ((SourceEntry source, AssetFileEntry entry) in prepared)
            {
                IndexEntry(entry, source);
                existing.Remove(source.persistentID);
            }
            if (m_identitiesActive)
            {
                foreach (AssetFileEntry removed in existing.Values)
                {
                    _ = m_identities.Unregister(removed);
                }
            }
        }
    }

    /// <summary>
    /// Determines whether an indexed source entry exists.
    /// </summary>
    /// <param name="path">
    /// The isolated source path.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the entry exists.
    /// </returns>
    public bool Exists(AssetPath path)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        string normalized = NormalizeAssetPath(path);
        lock (m_sync)
        {
            return m_entries.First(m_pathKey, normalized) is not null;
        }
    }

    /// <summary>
    /// Tries to resolve an indexed source entry.
    /// </summary>
    /// <param name="path">
    /// The isolated source path.
    /// </param>
    /// <param name="entry">
    /// The resolved entry when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the entry exists.
    /// </returns>
    public bool TryGetEntry(
        AssetPath path,
        out AssetFileEntry entry
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        string normalized = NormalizeAssetPath(path);
        lock (m_sync)
        {
            AssetFileEntry? found = m_entries.First(m_pathKey, normalized);
            if (found is null)
            {
                entry = null!;
                return false;
            }

            entry = found;
            return true;
        }
    }

    /// <summary>
    /// Gets a stable snapshot of indexed entries.
    /// </summary>
    /// <param name="includeDirectories">
    /// Whether directory entries should be included.
    /// </param>
    /// <returns>
    /// The indexed entries.
    /// </returns>
    public IReadOnlyList<AssetFileEntry> GetEntries(bool includeDirectories = true)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        lock (m_sync)
        {
            IReadOnlyList<AssetFileEntry> all = includeDirectories
                                                ? m_entries.All()
                                                : m_entries.Find(m_isDirectoryKey, false);

            return all
                .OrderBy(static x => x.assetPath.ToString(), StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    /// <summary>
    /// Gets immediate children of an indexed directory.
    /// </summary>
    /// <param name="parent">
    /// The isolated parent directory path.
    /// </param>
    /// <returns>
    /// The immediate child entries.
    /// </returns>
    public IReadOnlyList<AssetFileEntry> GetChildren(AssetPath parent)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        string normalizedParent = NormalizeAssetPath(parent);
        lock (m_sync)
        {
            IReadOnlyList<AssetFileEntry> children = m_entries
                .Find(m_parentPathKey, normalizedParent)
                .Where(x => !string.Equals(x.assetPath.ToString(), normalizedParent, StringComparison.Ordinal))
                .ToArray();
            return children
                .OrderBy(static x => x.isDirectory ? 0 : 1)
                .ThenBy(static x => x.assetPath.ToString(), StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    /// <summary>
    /// Polls normalized changes and refreshes the indexed source snapshot.
    /// </summary>
    /// <returns>
    /// The changes observed since the previous poll.
    /// </returns>
    public IReadOnlyList<AssetChangedEvent> PollChanges() => PollChanges(out _);

    /// <summary>
    /// Polls changes and reports whether watcher recovery requires a full rescan.
    /// </summary>
    /// <param name="requiresFullRescan">
    /// Whether the watcher reported an unreliable event stream.
    /// </param>
    /// <returns>
    /// The changes observed since the previous poll.
    /// </returns>
    public IReadOnlyList<AssetChangedEvent> PollChanges(out bool requiresFullRescan)
        => PollChanges(force: false, out requiresFullRescan);

    /// <summary>
    /// Waits for a quiet watcher window, refreshes the index, and returns queued changes.
    /// </summary>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public IReadOnlyList<AssetChangedEvent> WaitForIdle() => WaitForIdle(out _);

    /// <summary>
    /// Waits for queued changes and reports whether a full rescan is required.
    /// </summary>
    /// <param name="requiresFullRescan">
    /// Whether the watcher reported an unreliable event stream.
    /// </param>
    /// <returns>
    /// The normalized queued changes.
    /// </returns>
    public IReadOnlyList<AssetChangedEvent> WaitForIdle(out bool requiresFullRescan)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        if (!m_watcher.isWatching)
        {
            requiresFullRescan = false;
            return [];
        }

        WatcherPollResult result = m_watcher.WaitForIdle();
        requiresFullRescan = result.requiresFullRescan;
        if (result.changes.Count > 0 || requiresFullRescan)
        {
            RefreshSafely();
        }
        return result.changes;
    }

    /// <summary>
    /// Releases the resources owned by this implementation.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }

        m_disposed = true;
        m_watcher.Dispose();
        lock (m_sync)
        {
            DeactivateIdentitiesLocked();
            m_entries.RemoveAll();
        }
    }

    internal IReadOnlyList<AssetChangedEvent> PollChanges(
        bool force,
        out bool requiresFullRescan
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        WatcherPollResult result = m_watcher.Poll(force);
        requiresFullRescan = result.requiresFullRescan;
        if (result.changes.Count > 0 || requiresFullRescan)
        {
            RefreshSafely(!requiresFullRescan && result.changes.Count == 1 ? result.changes[0] : null);
        }
        return result.changes;
    }

    internal void ActivateIdentities()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        lock (m_sync)
        {
            if (m_identitiesActive)
            {
                return;
            }
            List<AssetFileEntry> registered = [];
            try
            {
                foreach (AssetFileEntry entry in m_entries.All())
                {
                    if (!m_identities.Register(entry, entry.identity.persistentID))
                    {
                        throw new InvalidOperationException(
                            $"Asset source entry '{entry.assetPath}' was already registered."
                        );
                    }
                    registered.Add(entry);
                }
                m_identitiesActive = true;
            }
            catch
            {
                foreach (AssetFileEntry entry in registered)
                {
                    _ = m_identities.Unregister(entry);
                }
                throw;
            }
        }
    }

    internal void DeactivateIdentities()
    {
        lock (m_sync)
        {
            DeactivateIdentitiesLocked();
        }
    }

    private void RefreshSafely(AssetChangedEvent? singleChange = null)
    {
        if (m_disposed)
        {
            return;
        }

        try
        {
            if (!m_refreshRequired
                && singleChange is { changeType: WatcherChangeTypes.Changed } change
                && IsIndexedFileCurrent(change.relativePath)
            ) {
                return;
            }
            Refresh();
            m_refreshRequired = false;
        }
        catch (IOException)
        {
            // A rename can briefly expose an incomplete directory snapshot. The next watcher
            // batch or explicit refresh will reconcile it without terminating the host process.
            m_refreshRequired = true;
        }
        catch (UnauthorizedAccessException)
        {
            // File permissions can change between enumeration and indexing.
            m_refreshRequired = true;
        }
    }

    private bool IsIndexedFileCurrent(string relativePath)
    {
        // A replacement can fold into a Changed event. Recheck the live file and sidecar identity
        // before reusing the index. The loader still reconciles the changed source bytes.
        AssetPath path = AssetPath.Project(relativePath);
        lock (m_sync)
        {
            AssetFileEntry? entry = m_entries.First(m_pathKey, path.ToString());
            if (entry is null
                || entry.isDirectory
                || entry.assetPath != path
                || !File.Exists(m_mounts[path.source].Resolve(path.localPath))
            ) {
                return false;
            }
            return entry.identity.persistentID == ResolveEntryID(path);
        }
    }

    private Guid ResolveEntryID(AssetPath path)
    {
        Guid sourceID = m_persistentIdentityResolver?.Invoke(path) ?? CreateFallbackPersistentID(path.ToString());
        return CreateEntryPersistentID(sourceID);
    }

    private List<SourceEntry> CollectEntries()
    {
        List<SourceEntry> entries = [];
        var identities = new HashSet<Guid>();
        foreach (AssetSourceMount mount in m_mounts.Values.OrderBy(static value => value.id.value, StringComparer.Ordinal))
        {
            var pending = new Stack<string>();
            pending.Push(string.Empty);
            while (pending.TryPop(out string? directory))
            {
                Add(new AssetPath(mount.id, directory), mount.isReadOnly, isDirectory: true);
                string absoluteDirectory = mount.Resolve(directory);
                foreach (string child in Directory.EnumerateDirectories(absoluteDirectory))
                {
                    string path = CombineLocalPath(directory, Path.GetFileName(child));
                    if (!m_sourcePolicy.IsIgnored(path, isDirectory: true))
                    {
                        pending.Push(path);
                    }
                }
                foreach (string child in Directory.EnumerateFiles(absoluteDirectory))
                {
                    string path = CombineLocalPath(directory, Path.GetFileName(child));
                    if (!m_sourcePolicy.IsIgnored(path, isDirectory: false))
                    {
                        Add(new AssetPath(mount.id, path), mount.isReadOnly, isDirectory: false);
                    }
                }
            }
        }
        return entries;

        void Add(
            AssetPath path,
            bool isReadOnly,
            bool isDirectory
        ) {
            Guid entryID = ResolveEntryID(path);
            if (!identities.Add(entryID))
            {
                throw new InvalidDataException($"Asset source path '{path}' duplicates a persistent entry identity.");
            }
            entries.Add(new SourceEntry(path, entryID, isReadOnly, isDirectory));
        }
    }

    private void IndexEntry(
        AssetFileEntry existing,
        SourceEntry source
    ) {
        AssetPath assetPath = source.path;
        bool isDirectory = source.isDirectory;
        string path = assetPath.ToString();
        existing.assetPath = assetPath;
        existing.isReadOnly = source.isReadOnly;
        existing.isSample = isDirectory && AssetSample.IsRoot(assetPath);
        existing.isSampleContent = m_assetSample.Contains(assetPath, isDirectory);
        existing.parentAssetPath = AssetPath.Parse(GetParentPath(path));
        existing.isDirectory = isDirectory;
        existing.extension = isDirectory
                             ? string.Empty
                             : Path.GetExtension(path).ToLowerInvariant();

        m_entries.Add(existing)
            .Set(m_pathKey, existing.assetPath.ToString())
            .Set(m_parentPathKey, existing.parentAssetPath.ToString())
            .Set(m_isDirectoryKey, existing.isDirectory)
            .Set(m_extensionKey, existing.extension);
    }

    private void UnregisterEntries()
    {
        foreach (AssetFileEntry entry in m_entries.All())
        {
            _ = m_identities.Unregister(entry);
        }
    }

    private void DeactivateIdentitiesLocked()
    {
        if (!m_identitiesActive)
        {
            return;
        }
        UnregisterEntries();
        m_identitiesActive = false;
    }

    private string NormalizeAssetPath(AssetPath path)
    {
        if (!path.isValid)
        {
            throw new ArgumentException("An isolated asset path is required.", nameof(path));
        }
        if (!m_mounts.ContainsKey(path.source))
        {
            throw new ArgumentException($"Asset source mount '{path.source}' is not indexed.", nameof(path));
        }
        return path.ToString();
    }

    private static string GetParentPath(string relativePath)
    {
        AssetPath path = AssetPath.Parse(relativePath ?? string.Empty);
        if (string.IsNullOrWhiteSpace(path.localPath))
        {
            return string.Empty;
        }

        int lastSeparator = path.localPath.LastIndexOf('/');
        string parent = lastSeparator < 0 ? string.Empty : path.localPath[..lastSeparator];

        return new AssetPath(path.source, parent).ToString();
    }

    private static string CombineLocalPath(
        string a,
        string b
    ) => NormalizeLocalPath(Path.Combine(NormalizeLocalPath(a), NormalizeLocalPath(b)));

    private static string NormalizeLocalPath(string relativePath)
        => AssetPath.Project(relativePath ?? string.Empty).localPath;

    private static Guid CreateFallbackPersistentID(string path)
    {
        byte[] pathBytes = Encoding.UTF8.GetBytes(path);
        Span<byte> namespaceBytes = stackalloc byte[16];
        new Guid("eac730be-e359-49f7-86c9-b3b09da457cc").TryWriteBytes(namespaceBytes);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(namespaceBytes);
        hash.AppendData(pathBytes);
        return new Guid(hash.GetHashAndReset().AsSpan(0, 16));
    }

    private static Guid CreateEntryPersistentID(Guid sourcePersistentID)
    {
        Span<byte> input = stackalloc byte[32];
        sourcePersistentID.TryWriteBytes(input[..16]);
        new Guid("f42622a8-893d-4d5d-b1c0-30910cf5378e").TryWriteBytes(input[16..]);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(input, hash);
        return new Guid(hash[..16]);
    }

    private readonly record struct SourceEntry(
        AssetPath path,
        Guid persistentID,
        bool isReadOnly,
        bool isDirectory
    );
}
