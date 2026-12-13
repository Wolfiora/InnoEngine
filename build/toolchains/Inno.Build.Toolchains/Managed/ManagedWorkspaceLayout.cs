using System.IO;
using System.Linq;
using System.Threading;

namespace Inno.Build.Toolchains;

internal sealed class ManagedWorkspaceLayout
{
    private const int DIRECTORY_KEY_LENGTH = 16;

    private readonly string m_marker;

    internal ManagedWorkspaceLayout(
        string root,
        string identity
    ) {
        this.directory = Path.Combine(root, identity[..DIRECTORY_KEY_LENGTH]);
        m_marker = Path.Combine(directory, identity + ".id");
    }

    internal string directory { get; }

    internal void Begin(
        BuildCachePublisher cache,
        string? targetID,
        CancellationToken cancellationToken
    ) {
        // The caller leases the short name. Check the full key before changing cache ownership or any outputs.
        bool claimed = File.Exists(m_marker);
        if (!claimed && Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
        {
            throw new InvalidDataException($"Managed workspace identity mismatch at '{directory}'.");
        }
        cache.BeginWorkingDirectory(directory, directory + ".lock", targetID, cancellationToken);
        if (!claimed)
        {
            File.Create(m_marker).Dispose();
        }
    }
}
