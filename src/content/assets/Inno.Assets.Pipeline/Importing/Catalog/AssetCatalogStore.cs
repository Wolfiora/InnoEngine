using System;
using System.IO;
using System.Security.Cryptography;
using Inno.Core.IO;
using Inno.Core.Serialization;

using IOFile = System.IO.File;

namespace Inno.Assets.Pipeline;

internal sealed class AssetCatalogStore
{
    private readonly AtomicFile m_atomicFile = new();
    private readonly SerializationRegistry? m_serialization;
    private readonly SerializationGeneration? m_serializationGeneration;

    private string m_databaseRoot;
    private string m_snapshotPath;
    private string m_journalPath;
    private long m_revision;

    internal AssetCatalogStore(
        string libraryRoot,
        SerializationRegistry serialization
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        m_serialization = serialization;
        m_databaseRoot = string.Empty;
        m_snapshotPath = string.Empty;
        m_journalPath = string.Empty;
        Bind(libraryRoot);
    }

    internal AssetCatalogStore(
        string libraryRoot,
        SerializationGeneration serialization
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        m_serializationGeneration = serialization;
        m_databaseRoot = string.Empty;
        m_snapshotPath = string.Empty;
        m_journalPath = string.Empty;
        Bind(libraryRoot);
    }

    internal string? committedHash { get; private set; }

    internal bool MatchesSnapshot(string hash)
    {
        if (!string.Equals(hash, committedHash, StringComparison.Ordinal)
            || IOFile.Exists(m_journalPath)
            || !IOFile.Exists(m_snapshotPath)
        ) {
            return false;
        }

        using FileStream stream = IOFile.OpenRead(m_snapshotPath);
        return string.Equals(hash, Convert.ToHexString(SHA256.HashData(stream)), StringComparison.Ordinal);
    }

    internal AssetMeta[] Load()
    {
        committedHash = null;
        string path = IOFile.Exists(m_journalPath) ? m_journalPath : m_snapshotPath;
        if (!IOFile.Exists(path))
        {
            return [];
        }
        try
        {
            AssetCatalogSnapshot snapshot = Deserialize<AssetCatalogSnapshot>(IOFile.ReadAllBytes(path));
            m_revision = snapshot.revision;
            if (string.Equals(path, m_journalPath, StringComparison.Ordinal))
            {
                Commit(DeserializeEntries(snapshot.entries));
            }
            return DeserializeEntries(snapshot.entries);
        }
        catch (Exception)
        {
            // An unreadable catalog is treated as empty.
            return [];
        }
    }

    internal void Commit(AssetMeta[] entries)
    {
        var snapshot = new AssetCatalogSnapshot
        {
            revision = m_revision + 1,
            entries = SerializeEntries(entries)
        };
        byte[] bytes = Serialize(snapshot);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        byte[]? previousJournal = IOFile.Exists(m_journalPath) ? IOFile.ReadAllBytes(m_journalPath) : null;
        m_atomicFile.WriteAllBytes(m_journalPath, bytes);
        try
        {
            m_atomicFile.WriteAllBytes(m_snapshotPath, bytes);
        }
        catch (Exception failure)
        {
            try
            {
                if (previousJournal is null)
                {
                    IOFile.Delete(m_journalPath);
                }
                else
                {
                    m_atomicFile.WriteAllBytes(m_journalPath, previousJournal);
                }
            }
            catch (Exception rollback)
            {
                throw new AggregateException("Asset catalog commit and journal compensation failed.", failure, rollback);
            }
            throw;
        }
        m_revision = snapshot.revision;
        committedHash = hash;
        try
        {
            IOFile.Delete(m_journalPath);
        }
        catch (IOException)
        {
            // The journal and snapshot now contain the same committed generation.
        }
        catch (UnauthorizedAccessException)
        {
            // The journal and snapshot now contain the same committed generation.
        }
    }

    internal void CopyLatestTo(string destinationLibraryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationLibraryRoot);
        string? sourcePath = LatestPathOrNull();
        if (sourcePath is null)
        {
            return;
        }
        string destinationRoot = GetDatabaseRoot(destinationLibraryRoot);
        Directory.CreateDirectory(destinationRoot);
        m_atomicFile.WriteAllBytes(Path.Combine(destinationRoot, "Catalog.snapshot"), IOFile.ReadAllBytes(sourcePath));
    }

    internal void PromoteTo(string destinationLibraryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationLibraryRoot);
        string destinationRoot = GetDatabaseRoot(destinationLibraryRoot);
        string destinationSnapshot = Path.Combine(destinationRoot, "Catalog.snapshot");
        string destinationJournal = Path.Combine(destinationRoot, "Catalog.journal");
        string? sourcePath = LatestPathOrNull();
        byte[]? candidate = sourcePath is null ? null : IOFile.ReadAllBytes(sourcePath);
        byte[]? previous = IOFile.Exists(destinationSnapshot) ? IOFile.ReadAllBytes(destinationSnapshot) : null;
        Directory.CreateDirectory(destinationRoot);
        bool snapshotChanged = false;
        try
        {
            if (candidate is null)
            {
                IOFile.Delete(destinationSnapshot);
            }
            else
            {
                m_atomicFile.WriteAllBytes(destinationSnapshot, candidate);
            }
            snapshotChanged = true;
            IOFile.Delete(destinationJournal);
        }
        catch (Exception failure)
        {
            if (snapshotChanged)
            {
                try
                {
                    if (previous is null)
                    {
                        IOFile.Delete(destinationSnapshot);
                    }
                    else
                    {
                        m_atomicFile.WriteAllBytes(destinationSnapshot, previous);
                    }
                }
                catch (Exception rollback)
                {
                    throw new AggregateException("Asset catalog promotion and snapshot compensation failed.", failure, rollback);
                }
            }
            throw;
        }

        m_databaseRoot = destinationRoot;
        m_snapshotPath = destinationSnapshot;
        m_journalPath = destinationJournal;
    }

    private void Bind(string libraryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryRoot);
        m_databaseRoot = GetDatabaseRoot(libraryRoot);
        Directory.CreateDirectory(m_databaseRoot);
        Directory.CreateDirectory(Path.Combine(m_databaseRoot, "Diagnostics"));
        m_snapshotPath = Path.Combine(m_databaseRoot, "Catalog.snapshot");
        m_journalPath = Path.Combine(m_databaseRoot, "Catalog.journal");
    }

    private string? LatestPathOrNull()
    {
        if (IOFile.Exists(m_journalPath))
        {
            return m_journalPath;
        }
        return IOFile.Exists(m_snapshotPath) ? m_snapshotPath : null;
    }

    private byte[][] SerializeEntries(AssetMeta[] entries)
    {
        var result = new byte[entries.Length][];
        for (int i = 0; i < entries.Length; i++)
        {
            result[i] = Serialize(entries[i]);
        }
        return result;
    }

    private AssetMeta[] DeserializeEntries(byte[][] entries)
    {
        var result = new AssetMeta[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            result[i] = Deserialize<AssetMeta>(entries[i]);
        }
        return result;
    }

    private byte[] Serialize<T>(T value)
        where T : class, ISerializable
            => m_serializationGeneration is null
               ? m_serialization!.Serialize(value)
               : m_serializationGeneration.Serialize(value);

    private T Deserialize<T>(ReadOnlySpan<byte> bytes)
        where T : class, ISerializable
            => m_serializationGeneration is null
               ? m_serialization!.Deserialize<T>(bytes)
               : m_serializationGeneration.Deserialize<T>(bytes);

    private static string GetDatabaseRoot(string libraryRoot) => Path.Combine(Path.GetFullPath(libraryRoot), "AssetDatabase");
}
