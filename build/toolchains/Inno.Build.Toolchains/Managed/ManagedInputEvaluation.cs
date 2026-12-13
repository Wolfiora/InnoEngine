using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

internal sealed class ManagedInputEvaluation : IDisposable
{
    private readonly CoordinatedFileLease? m_ownership;
    private readonly BuildCachePublisher? m_cache;
    private readonly string m_directory;
    private readonly string? m_targetID;

    private ManagedInputEvaluation(
        IReadOnlyDictionary<string, string> properties,
        CoordinatedFileLease? ownership,
        BuildCachePublisher? cache,
        string directory,
        string? targetID
    ) {
        this.properties = properties;
        m_ownership = ownership;
        m_cache = cache;
        m_directory = directory;
        m_targetID = targetID;
    }

    /// <inheritdoc/>
    public void Dispose() => m_ownership?.Dispose();

    internal IReadOnlyDictionary<string, string> properties { get; }

    internal void Complete(CancellationToken cancellationToken)
        => m_cache?.Record(m_directory, m_directory + ".lock", [], null, m_targetID, cancellationToken);

    internal sealed class Factory
    {
        private readonly BuildCacheOwnerCatalog m_buildCacheOwnerCatalog = new();
        private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();

        internal async ValueTask<ManagedInputEvaluation> OpenAsync(
            NativeBuildContext context,
            DotNetSdkDescriptor sdk,
            string project,
            IReadOnlyDictionary<string, string> properties,
            CancellationToken cancellationToken
        ) {
        var leases = new FileLeaseSource();
            // An explicitly supplied SDK layout remains the caller's owned concurrency boundary.
            if (properties.Keys.Any(static name => name.Equals("ArtifactsPath", StringComparison.OrdinalIgnoreCase)))
            {
                return new(properties, null, null, string.Empty, null);
            }
            string identity = m_nativeBuildFingerprint.Create(
                new[]
                {
                    "managed-input-layout",
                    context.engineRoot,
                    project,
                    sdk.hostPath,
                    sdk.cliPath,
                    sdk.sdkIdentity
                }
                    .Concat(
                        properties.OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                            .Select(static pair => pair.Key + "=" + pair.Value)
                    ),
                []
            );
            string root = Path.Combine(context.engineRoot, "artifacts", "managed", "evaluations");
            string directory = Path.Combine(root, identity);
            var cache = new BuildCachePublisher(root, BuildCacheArtifactRole.ReusableWorkspace);
            m_buildCacheOwnerCatalog.Register(context.engineRoot, root, "managed-evaluations", cache.role, cancellationToken);
            using FileLease activity = await cache.AcquireUseAsync(cancellationToken).ConfigureAwait(false);
            CoordinatedFileLease ownership = await leases.AcquireCoordinatedAsync(
                Path.Combine(root, "owner.lock"),
                directory + ".lock",
                Timeout.InfiniteTimeSpan,
                cancellationToken: cancellationToken
            ).ConfigureAwait(false);
            try
            {
                string? target = properties.TryGetValue("InnoNativeTarget", out string? selected) ? selected : context.toolchain?.targetID;
                cache.BeginWorkingDirectory(directory, directory + ".lock", target, cancellationToken);
                Dictionary<string, string> isolated = properties.ToDictionary(
                    static pair => pair.Key,
                    static pair => pair.Value,
                    StringComparer.OrdinalIgnoreCase
                );
                isolated.Add("ArtifactsPath", directory);
                return new(new ReadOnlyDictionary<string, string>(isolated), ownership, cache, directory, target);
            }
            catch
            {
                ownership.Dispose();
                throw;
            }
        }
    }
}
