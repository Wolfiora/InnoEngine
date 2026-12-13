using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Content;
using Inno.Core.IO;
using Inno.Core.Jobs;

namespace Inno.Adapter.Content.FileSystem;

/// <summary>
/// Coordinates complete cache validation, generation publication, and reader-safe retirement across processes.
/// </summary>
public sealed class FileContentPreparation
{
    private readonly FileContentCacheOptions m_options;
    private readonly ContentCacheValidator m_validator = new();
    private readonly ContentCachePublication m_publication;
    private readonly ContentCacheRetirement m_retirement = new();

    /// <summary>
    /// Creates a preparation service bound to one application cache and its lock policy.
    /// </summary>
    /// <param name="options">
    /// The host-selected cache root and bounded lock wait shared by concurrent preparations.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The host did not provide cache options.
    /// </exception>
    public FileContentPreparation(FileContentCacheOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        m_options = options;
        m_publication = new ContentCachePublication(m_validator);
    }

    /// <summary>
    /// Reuses only a completely verified generation or publishes a fully validated replacement.
    /// </summary>
    /// <param name="source">
    /// The borrowed immutable store retained by the caller until preparation completes.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation before ownership is returned; already committed content remains valid.
    /// </param>
    /// <returns>
    /// A caller-owned store pinning the selected generation, with separate post-publication cleanup diagnostics.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The source cannot produce the indexed content or candidate validation fails.
    /// </exception>
    /// <exception cref="TimeoutException">
    /// Another preparing process retains exclusive ownership beyond the host-selected timeout.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Preparation was canceled; no store ownership is returned.
    /// </exception>
    public async ValueTask<FileContentStore> PrepareAsync(
        IRuntimeContentStore source,
        CancellationToken cancellationToken = default
    ) {
        var paths = new PathBoundary();
        var leasesService = new FileLeaseSource();
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        string cache = Path.Combine(m_options.applicationCacheRoot, "Content", source.descriptor.contentHash);
        paths.RequireUnlinkedPath(m_options.applicationCacheRoot, cache);
        paths.RequireUnlinkedPath(cache, Path.Combine(cache, "install.lock"));
        using FileLease writer = await leasesService.AcquireAsync(
            Path.Combine(cache, "install.lock"),
            m_options.lockTimeout,
            cancellationToken
        ).ConfigureAwait(false);
        foreach (string entry in new[] { "generations", "staging", "leases", "current" })
        {
            paths.RequireUnlinkedPath(cache, Path.Combine(cache, entry));
        }
        Directory.CreateDirectory(Path.Combine(cache, "generations"));
        string? current = ReadCurrent(cache);
        bool valid = current is not null
                     && File.Exists(paths.RequireUnlinkedPath(cache, Path.Combine(cache, "leases", current + ".lock")))
                     && await JobResourceManager.instance.RunAsync(() => m_validator.Validate(
                         Path.Combine(cache, "generations", current),
                         source.index,
                         cancellationToken
                     ), cancellationToken).ConfigureAwait(false);
        if (!valid)
        {
            current = await m_publication.PublishAsync(cache, source, cancellationToken).ConfigureAwait(false);
        }
        FileLease reader = await leasesService.AcquireSharedAsync(
            Path.Combine(cache, "leases", current + ".lock"),
            m_options.lockTimeout,
            cancellationToken
        ).ConfigureAwait(false);
        try
        {
            IReadOnlyList<string> diagnostics = await m_retirement.RetireAsync(cache, current!).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new FileContentStore(
                source.descriptor,
                source.index,
                new ContentCacheGeneration(Path.Combine(cache, "generations", current!), reader),
                diagnostics
            );
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private string? ReadCurrent(string cache)
    {
        string pointer = Path.Combine(cache, "current");
        try
        {
            if (new FileInfo(pointer).Length != 32)
            {
                return null;
            }
            string value = File.ReadAllText(pointer);
            return Guid.TryParseExact(value, "N", out _) ? value : null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
