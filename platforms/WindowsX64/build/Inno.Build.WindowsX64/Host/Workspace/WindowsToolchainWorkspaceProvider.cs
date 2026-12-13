using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.WindowsX64;

/// <summary>
/// Owns stable bounded Windows junctions for native compiler workspaces.
/// </summary>
public sealed class WindowsToolchainWorkspaceProvider : IToolchainWorkspaceProvider
{
    private readonly FileLeaseSource m_leases = new();

    /// <inheritdoc/>
    public string identity => Path.Combine(Path.GetTempPath(), "InnoTools");

    /// <inheritdoc/>
    public async ValueTask<ToolchainWorkingDirectory> OpenAsync(
        string physicalPath,
        CancellationToken cancellationToken = default
    ) {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows execution workspaces require a Windows host.");
        }
        if (!Path.IsPathFullyQualified(physicalPath))
        {
            throw new ArgumentException("Toolchain workspaces require absolute owner paths.", nameof(physicalPath));
        }
        string physical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(physicalPath));
        string alias = GetAliasPath(physical);
        string leaf = alias + ".lock";
        string owner = Path.Combine(Path.GetDirectoryName(leaf)!, "owner.lock");
        CoordinatedFileLease lease = await m_leases.AcquireCoordinatedAsync(
            owner,
            leaf,
            Timeout.InfiniteTimeSpan,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = new WindowsToolchainDirectory(physical, alias);
            return new ToolchainWorkingDirectory(directory.toolPath, new Ownership(directory, lease, owner, leaf));
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private string GetAliasPath(string physicalPath)
    {
        string hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(physicalPath.ToUpperInvariant())))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return Path.Combine(identity, hash);
    }

    private sealed class Ownership(
        WindowsToolchainDirectory directory,
        CoordinatedFileLease lease,
        string owner,
        string leaf
    ) : IDisposable
    {
        private readonly FileLeaseSource m_leases = new();

        /// <inheritdoc/>
        public void Dispose()
        {
            try
            {
                directory.Dispose();
            }
            finally
            {
                lease.Dispose();
            }
            try
            {
                using FileLease retirement = m_leases.AcquireAsync(owner, TimeSpan.Zero).AsTask().GetAwaiter().GetResult();
                File.Delete(leaf);
            }
            catch (TimeoutException)
            {
                // A waiter retains the same coordination domain and retires the leaf when it finishes.
            }
        }
    }
}
