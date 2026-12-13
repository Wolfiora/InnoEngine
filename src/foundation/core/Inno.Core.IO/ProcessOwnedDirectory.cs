using System;
using System.IO;

namespace Inno.Core.IO;

/// <summary>
/// Claims a new temporary directory before payload writes and preserves failed cleanup for later retirement.
/// </summary>
public sealed class ProcessOwnedDirectory : IDisposable
{
    private readonly FileLeaseSource m_leases = new();
    private readonly PathBoundary m_paths = new();
    private readonly ProcessDirectoryStore m_store = new();
    private readonly string m_root;
    private readonly string m_record;
    private readonly ProcessOwnerStamp m_owner;
    private CoordinatedFileLease? m_lease;

    internal ProcessOwnedDirectory(
        string root,
        string path,
        string record,
        ProcessOwnerStamp owner,
        CoordinatedFileLease lease
    ) {
        m_root = root;
        this.directory = path;
        m_record = record;
        m_owner = owner;
        m_lease = lease;
    }

    /// <summary>
    /// Gets the newly claimed absolute directory; its parent and persistent lease are not payloads.
    /// </summary>
    public string directory { get; }

    /// <summary>
    /// Releases only this directory after its other recorded process lifetimes have exited.
    /// </summary>
    /// <exception cref="IOException">
    /// Removal failed; its explicit claim remains available for later retirement.
    /// </exception>
    public void Dispose()
    {
        CoordinatedFileLease? lease = m_lease;
        if (lease is null)
        {
            return;
        }
        m_lease = null;
        lease.Dispose();
        try
        {
            using CoordinatedFileLease retirement = m_leases
                .AcquireCoordinatedAsync(Path.Combine(m_root, "owner.lock"), directory + ".work.lock", TimeSpan.FromSeconds(5))
                .AsTask()
                .GetAwaiter()
                .GetResult();
            if (m_store.QueryOwners(m_record, m_owner) != ProcessOwnerState.Exited)
            {
                throw new IOException("A temporary directory still has an active or unverifiable subprocess owner.");
            }
            if (Directory.Exists(directory))
            {
                Directory.Delete(m_paths.RequireUnlinkedPath(m_root, directory), recursive: true);
            }
            // The claim authorizes later leaf retirement under the owner's exclusive gate.
        }
        catch (TimeoutException failure)
        {
            throw new IOException("A temporary directory still has a registering subprocess reader.", failure);
        }
    }
}
