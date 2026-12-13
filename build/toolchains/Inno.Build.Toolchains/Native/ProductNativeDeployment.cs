using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

/// <summary>
/// Materializes an explicitly built host-native closure into one application's deployment directory.
/// </summary>
public sealed class ProductNativeDeployment
{
    private readonly BuildArtifactManifest m_buildArtifactManifest = new();

    /// <summary>
    /// Validates the application's native tree and atomically replaces it when its exact contents differ.
    /// </summary>
    /// <param name="products">
    /// Validated runtime and optional authoring products returned by the declared product plan.
    /// All products must use the same target; each component can appear once.
    /// </param>
    /// <param name="plan">
    /// The explicit component closure and deployment mapping used to produce these products.
    /// </param>
    /// <param name="applicationDirectory">
    /// The managed output directory receiving the complete native tree.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels ownership acquisition or staging before the atomic installation starts.
    /// </param>
    /// <returns>
    /// Completion after the complete native tree has been validated under exclusive publication ownership.
    /// Identical deployments retain their files, including libraries loaded by a running application.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The product closure is empty, contains duplicate components or mixes targets.
    /// </exception>
    /// <exception cref="IOException">
    /// A product cannot be validated, copied or installed; the prior native tree remains available.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The operation was canceled before installation; the previous native tree is unchanged.
    /// </exception>
    public ValueTask InstallAsync(
        IReadOnlyList<NativeBuildProduct> products,
        ProductNativeBuildPlan plan,
        string applicationDirectory,
        CancellationToken cancellationToken = default
    ) => MaterializeAsync(products, plan, applicationDirectory, false, cancellationToken);

    /// <summary>
    /// Writes a new native tree into an unpublished candidate exclusively owned by the caller.
    /// </summary>
    /// <param name="products">
    /// The pinned, validated products to copy into the candidate.
    /// </param>
    /// <param name="plan">
    /// The explicit component layout and neutral deployment metadata.
    /// </param>
    /// <param name="applicationDirectory">
    /// An existing caller-owned candidate with no native subtree.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels copying or final input verification before the caller publishes.
    /// </param>
    /// <returns>
    /// Completion after copying and verifying payload, without creating transaction metadata in the candidate.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The product closure or candidate path is invalid.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The caller has not created its owned candidate.
    /// </exception>
    /// <exception cref="IOException">
    /// The native tree already exists, or an input cannot be verified or copied.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation prevents completing the unpublished candidate.
    /// </exception>
    /// <remarks>
    /// The caller must retain exclusive ownership and discard the entire candidate on failure or cancellation.
    /// This operation neither selects a publication nor replaces an existing native tree.
    /// </remarks>
    public ValueTask StageAsync(
        IReadOnlyList<NativeBuildProduct> products,
        ProductNativeBuildPlan plan,
        string applicationDirectory,
        CancellationToken cancellationToken = default
    ) => MaterializeAsync(products, plan, applicationDirectory, true, cancellationToken);

    private async ValueTask MaterializeAsync(
        IReadOnlyList<NativeBuildProduct> products,
        ProductNativeBuildPlan plan,
        string applicationDirectory,
        bool ownedCandidate,
        CancellationToken cancellationToken
    ) {
        var pathsService = new PathBoundary();
        var leases = new FileLeaseSource();
        var directories = new ProcessDirectoryStore();
        var atomicDirectory = new AtomicDirectory();
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);
        NativeBuildProduct[] closure = products.ToArray();
        if (closure.Length == 0 || closure.Any(static product => product is null)
            || closure.Select(static product => product.targetID).Distinct().Count() != 1
            || closure.Select(static product => product.component).Distinct().Count() != closure.Length
        ) {
            throw new ArgumentException(
                "Native deployment requires a nonempty closure of unique components for one target.",
                nameof(products)
            );
        }
        string destination = Path.Combine(Path.GetFullPath(applicationDirectory), "native");
        if (ownedCandidate)
        {
            if (!Directory.Exists(applicationDirectory))
            {
                throw new DirectoryNotFoundException("Native staging requires an existing caller-owned candidate.");
            }
            pathsService.RequireUnlinkedPath(Path.GetFullPath(applicationDirectory), destination);
            if (Directory.Exists(destination) || File.Exists(destination))
            {
                throw new IOException("Native staging requires a candidate without a native subtree.");
            }
        }
        using FileLease? ownership = ownedCandidate ? null : await leases.AcquireAsync(
            destination + ".lock",
            Timeout.InfiniteTimeSpan,
            cancellationToken
        ).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateProducts(closure, cancellationToken);
        IReadOnlyDictionary<string, string> files = plan.CreateDeploymentFiles(closure);
        IReadOnlyDictionary<string, byte[]> contributed = plan.deploymentMetadata?.Invoke(closure, files)
                                                          ?? new Dictionary<string, byte[]>();
        var metadata = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        StringComparer paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<string> payloadPaths = files.Keys.Select(relative => pathsService.Resolve(destination, relative)).ToHashSet(paths);
        var metadataPaths = new HashSet<string>(paths);
        foreach ((string relative, byte[] content) in contributed)
        {
            if (string.IsNullOrWhiteSpace(relative) || relative.Replace('\\', '/').Split('/').Any(static part => part is "" or "." or ".."))
            {
                throw new InvalidDataException("Native deployment metadata must use literal relative file paths.");
            }
            string path = pathsService.Resolve(destination, relative);
            if (payloadPaths.Contains(path) || !metadataPaths.Add(path))
            {
                throw new InvalidDataException("Native deployment metadata cannot replace a payload file.");
            }
            metadata.Add(relative, content?.ToArray() ?? throw new InvalidDataException("Native deployment metadata has no bytes."));
        }
        if (!ownedCandidate && HasSameFiles(destination, files, metadata, cancellationToken))
        {
            ValidateProducts(closure, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }
        using ProcessOwnedDirectory? stagingOwner = ownedCandidate
            ? null
            : await directories.CreateAsync(Path.GetDirectoryName(destination)!, cancellationToken).ConfigureAwait(false);
        string staging = stagingOwner?.directory ?? destination;
        if (ownedCandidate)
        {
            Directory.CreateDirectory(staging);
        }
        try
        {
            foreach ((string relative, string file) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string output = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await using (FileStream source = File.OpenRead(file))
                await using (var target = new FileStream(output, FileMode.CreateNew))
                {
                    await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                }
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(output, File.GetUnixFileMode(file));
                }
            }
            foreach ((string relative, byte[] bytes) in metadata)
            {
                string output = pathsService.Resolve(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await File.WriteAllBytesAsync(output, bytes, cancellationToken).ConfigureAwait(false);
            }
            ValidateProducts(closure, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!ownedCandidate)
                {
                    atomicDirectory.Install(staging, destination);
                }
            }
            catch (DirectoryCleanupException cleanupFailure)
            {
                Console.Error.WriteLine(cleanupFailure.Message);
            }
        }
        finally
        {
            stagingOwner?.Dispose();
        }
    }

    private void ValidateProducts(
        IReadOnlyList<NativeBuildProduct> products,
        CancellationToken cancellationToken
    ) {
        foreach (NativeBuildProduct product in products)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!m_buildArtifactManifest.IsComplete(product.directory, product.fingerprint, ["Outputs", "Metadata"]))
            {
                throw new InvalidDataException($"Native product '{product.component}' changed after publication.");
            }
        }
    }

    private bool HasSameFiles(
        string directory,
        IReadOnlyDictionary<string, string> files,
        IReadOnlyDictionary<string, byte[]> metadata,
        CancellationToken cancellationToken
    ) {
        var paths = new PathBoundary();
        if (!Directory.Exists(directory))
        {
            return false;
        }
        int count = 0;
        foreach (string deployed in paths.EnumerateFiles(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(directory, deployed);
            if (metadata.TryGetValue(relative, out byte[]? bytes))
            {
                if (!File.ReadAllBytes(deployed).AsSpan().SequenceEqual(bytes))
                {
                    return false;
                }
                count++;
                continue;
            }
            if (!files.TryGetValue(relative, out string? source)
                || new FileInfo(deployed).Length != new FileInfo(source).Length
            ) {
                return false;
            }
            using FileStream deployedStream = File.OpenRead(deployed);
            using FileStream sourceStream = File.OpenRead(source);
            if (!SHA256.HashData(deployedStream).AsSpan().SequenceEqual(SHA256.HashData(sourceStream)))
            {
                return false;
            }
            if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(deployed) != File.GetUnixFileMode(source))
            {
                return false;
            }
            count++;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return count == files.Count + metadata.Count;
    }
}
