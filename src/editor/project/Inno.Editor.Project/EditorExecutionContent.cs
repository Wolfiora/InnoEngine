using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Build;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Core.Settings;

namespace Inno.Editor.Project;

internal sealed class EditorExecutionContent(
    string projectDirectory,
    AssetPipeline assets,
    ProjectSettingsStore settings,
    SerializationRegistry serialization
) : IDisposable
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly PathBoundary m_paths = new();
    private readonly string m_root = Path.Combine(projectDirectory, "Library", "Artifacts", "ExecutionContent");
    private readonly ContentPackWriter m_writer = new();
    private string? m_directory;
    private string? m_identity;
    private string? m_audioSettingsHash;
    private string? m_pack;
    private int m_useState;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref m_useState, 2, 0) == 1)
        {
            throw new RetirementPendingException("Runtime content preparation must finish before the project closes.");
        }
        if (m_directory is string directory)
        {
            ProcessOwnedDirectory.RetireForCurrentProcessAsync(directory).AsTask().GetAwaiter().GetResult();
            m_directory = null;
        }
    }

    internal async Task<TResult> UseAsync<TResult>(
        Func<string, CancellationToken, Task<TResult>> consume,
        bool committedOnly,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(consume);
        cancellationToken.ThrowIfCancellationRequested();
        int state = Interlocked.CompareExchange(ref m_useState, 1, 0);
        ObjectDisposedException.ThrowIf(state == 2, this);
        if (state != 0)
        {
            throw new InvalidOperationException("An Editor execution candidate is already using the runtime content.");
        }
        try
        {
            // Capture the authoring generation on the caller's owner thread before yielding.
            using SerializationGeneration generation = serialization.CaptureGeneration();
            byte[]? audioSettingsBytes = settings.TryGet(AudioProjectSettings.settingID, out AudioProjectSettings? audioSettings)
                                         && audioSettings is not null
                                         ? generation.Serialize(audioSettings, m_assetSerializationContext.Create(assets))
                                         : null;
            string? audioSettingsHash = audioSettingsBytes is null
                                        ? null
                                        : Convert.ToHexString(SHA256.HashData(audioSettingsBytes));
            string? raw = null;
            string? packed = null;
            string? retained = null;
            (string, string?) PrepareDestination()
            {
                string directory = m_directory ??= CreateStorage(cancellationToken);
                raw = m_paths.RequireUnlinkedPath(directory, Path.Combine(directory, "Raw"));
                packed = m_paths.RequireUnlinkedPath(directory, Path.Combine(directory, "Packed"));
                DeleteRaw(raw);
                if (Directory.Exists(packed))
                {
                    foreach (string file in m_paths.EnumerateFiles(packed))
                    {
                        if (!string.Equals(file, m_pack, StringComparison.Ordinal))
                        {
                            File.Delete(file);
                        }
                    }
                }
                retained = File.Exists(m_pack) && m_audioSettingsHash == audioSettingsHash ? m_identity : null;
                return (raw, retained);
            }

            try
            {
                Task<string> export;
                if (committedOnly)
                {
                    export = assets.ExportCommittedRuntimeArtifactsAsync(PrepareDestination, cancellationToken);
                }
                else
                {
                    (string destination, string? previousIdentity) = PrepareDestination();
                    export = assets.ExportRuntimeArtifactsIfChangedAsync(destination, previousIdentity, cancellationToken);
                }
                string identity = await export.ConfigureAwait(false);
                if (!string.Equals(identity, retained, StringComparison.Ordinal))
                {
                    if (audioSettingsBytes is not null)
                    {
                        await File.WriteAllBytesAsync(
                            Path.Combine(raw!, AudioProjectSettings.SETTING_PROTOCOL_ID + ".inno"),
                            audioSettingsBytes,
                            cancellationToken
                        ).ConfigureAwait(false);
                    }
                    (string path, _) = await m_writer.WriteAsync(raw!, packed!, generation, cancellationToken)
                        .ConfigureAwait(false);
                    if (m_pack is string previous && !string.Equals(path, previous, StringComparison.Ordinal))
                    {
                        File.Delete(previous);
                    }
                    m_pack = path;
                    m_identity = identity;
                    m_audioSettingsHash = audioSettingsHash;
                }
            }
            finally
            {
                if (raw is not null)
                {
                    DeleteRaw(raw);
                }
            }
            return await consume(m_pack!, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            // A rejected copy may have lost integrity after it was published on disk.
            m_identity = null;
            throw;
        }
        finally
        {
            Volatile.Write(ref m_useState, 0);
        }
    }

    private string CreateStorage(CancellationToken cancellationToken)
    {
        ProcessOwnedDirectory.RetireExitedAsync(m_root, cancellationToken).AsTask().GetAwaiter().GetResult();
        return ProcessOwnedDirectory.CreateForProcessAsync(m_root, Guid.NewGuid().ToString("N"), cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
    }

    private static void DeleteRaw(string raw)
    {
        if (Directory.Exists(raw))
        {
            Directory.Delete(raw, recursive: true);
        }
    }
}
