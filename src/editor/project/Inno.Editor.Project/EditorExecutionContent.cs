using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets.Pipeline;
using Inno.Build;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Extensibility.Reload;
using Inno.Plugins.Authoring;
using Inno.Runtime;

namespace Inno.Editor.Project;

internal sealed class EditorExecutionContent(
    string projectDirectory,
    AssetPipeline assets,
    ProjectSettingsStore settings,
    PluginEnvironment plugins,
    SerializationRegistry serialization,
    GenerationCoordinator generations,
    IGameContentCompiler? targetCompiler
) : IDisposable
{
    private readonly PathBoundary m_paths = new();
    private readonly string m_root = Path.Combine(projectDirectory, "Library", "Artifacts", "ExecutionContent");
    private readonly ContentPackWriter m_writer = new();
    private string? m_directory;
    private string? m_identity;
    private string? m_pack;
    private byte[]? m_projectSettings;
    private byte[]? m_pluginSettings;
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
            byte[] projectSettings = settings.CaptureDocument();
            GameRuntimePlugin[] contributors = plugins.activePlugins.Select(static plugin => new GameRuntimePlugin
            {
                id = plugin.manifest.pluginId,
                dependencies = plugin.manifest.dependencies.ToArray(),
                overrides = plugin.manifest.overrides.ToArray(),
                settings = plugin.manifest.settingContributions.ToArray()
            }).ToArray();
            byte[] pluginSettings = generation.Encode(
                writer => new RuntimeProjectSettings().WritePlayContributors(writer, contributors)
            );
            string? raw = null;
            string? packed = null;
            string? target = null;
            string? retained = null;

            (string, string?) PrepareDestination()
            {
                string directory = m_directory ??= CreateStorage(cancellationToken);
                raw = m_paths.RequireUnlinkedPath(directory, Path.Combine(directory, "Raw"));
                target = m_paths.RequireUnlinkedPath(directory, Path.Combine(directory, "Target"));
                packed = m_paths.RequireUnlinkedPath(directory, Path.Combine(directory, "Packed"));
                DeleteRaw(raw);
                DeleteRaw(target);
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
                if (File.Exists(m_pack) && projectSettings.AsSpan().SequenceEqual(m_projectSettings)
                    && pluginSettings.AsSpan().SequenceEqual(m_pluginSettings)
                ) {
                    retained = m_identity;
                }
                return (raw, retained);
            }

            try
            {
                // Target compilation still reads the asset loader after the export's own lease ends.
                // Release publication before handing the detached pack to the worker.
                using IDisposable staging = generations.AcquireRead("stage execution content");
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
                long assetRevision = assets.revision;
                string identity = await export.ConfigureAwait(false);
                if (assetRevision != assets.revision)
                {
                    throw new InvalidOperationException("Assets changed while preparing runtime content. Retry Play.");
                }
                if (!string.Equals(identity, retained, StringComparison.Ordinal))
                {
                    if (targetCompiler is not null)
                    {
                        await StageTargetAsync(raw!, target!, generation, cancellationToken).ConfigureAwait(false);
                        if (assetRevision != assets.revision)
                        {
                            throw new InvalidOperationException("Assets changed while staging Play target artifacts. Retry Play.");
                        }
                    }
                    await File.WriteAllBytesAsync(
                        Path.Combine(raw!, SettingsFileNames.PROJECT),
                        projectSettings,
                        cancellationToken
                    ).ConfigureAwait(false);
                    await File.WriteAllBytesAsync(
                        Path.Combine(raw!, RuntimeProjectSettings.PLUGIN_SETTINGS_KEY),
                        pluginSettings,
                        cancellationToken
                    ).ConfigureAwait(false);
                    (string path, _) = await m_writer.WriteAsync(raw!, packed!, generation, cancellationToken)
                        .ConfigureAwait(false);
                    if (assetRevision != assets.revision)
                    {
                        throw new InvalidOperationException("Assets changed while packing runtime content. Retry Play.");
                    }
                    if (m_pack is string previous && !string.Equals(path, previous, StringComparison.Ordinal))
                    {
                        File.Delete(previous);
                    }
                    m_pack = path;
                    m_identity = identity;
                    m_projectSettings = projectSettings;
                    m_pluginSettings = pluginSettings;
                }
            }
            finally
            {
                if (raw is not null) DeleteRaw(raw);
                if (target is not null) DeleteRaw(target);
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

    private async Task StageTargetAsync(
        string raw,
        string target,
        SerializationGeneration generation,
        CancellationToken cancellationToken
    ) {
        IGameContentCompiler compiler = targetCompiler!;
        var context = new GameBuildContentContext(new BuildProfile { target = compiler.target }, target, generation);
        try
        {
            await context.StageAsync(compiler, raw, Task.CompletedTask, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            throw new InvalidOperationException(
                $"Play target artifact staging failed for '{compiler.target}': {failure.Message}",
                failure
            );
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
