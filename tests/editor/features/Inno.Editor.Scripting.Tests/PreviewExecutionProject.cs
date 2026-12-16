using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Runtime;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

internal sealed class PreviewExecutionProject : IScriptExecutionProject, IDisposable
{
    private readonly ScriptingFixture m_fixture;
    private readonly ScriptExecutionSupervisor m_supervisor;

    internal PreviewExecutionProject(ScriptingFixture fixture)
    {
        m_fixture = fixture;
        m_supervisor = new ScriptExecutionSupervisor(typeof(AuthoringTestHost).Module.ModuleVersionId, Launch, fixture.workerBudget);
    }

    /// <inheritdoc/>
    public string projectDirectory => m_fixture.projectRoot;

    /// <inheritdoc/>
    public async Task<TResult> UseRuntimeContentPackAsync<TResult>(
        Func<string, CancellationToken, Task<TResult>> consume,
        CancellationToken cancellationToken = default
    ) {
        using SerializationGeneration generation = m_fixture.host.serialization.CaptureGeneration();
        string directory = Path.Combine(projectDirectory, "Library", "Preview", Guid.NewGuid().ToString("N"));
        string raw = Path.Combine(directory, "Raw");
        string packed = Path.Combine(directory, "Packed");
        byte[] settings = m_fixture.CaptureProjectSettings();
        byte[] plugins = generation.Encode(writer => new RuntimeProjectSettings().WritePlayContributors(writer, []));
        await m_fixture.assets.ExportRuntimeArtifactsIfChangedAsync(raw, null, cancellationToken);
        File.WriteAllBytes(Path.Combine(raw, SettingsFileNames.PROJECT), settings);
        File.WriteAllBytes(Path.Combine(raw, RuntimeProjectSettings.PLUGIN_SETTINGS_KEY), plugins);
        (string pack, _) = await new ContentPackWriter().WriteAsync(raw, packed, generation, cancellationToken);
        return await consume(pack, cancellationToken);
    }

    /// <inheritdoc/>
    public void Dispose() => m_supervisor.DisposeAsync().AsTask().GetAwaiter().GetResult();

    internal ScriptExecutionSupervisor supervisor => m_supervisor;

    internal int launchCount { get; private set; }

    internal ScriptExecutionSession CreateSession() => new(this, m_supervisor);

    private ProcessStartInfo Launch()
    {
        launchCount++;
        var launch = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet");
        launch.ArgumentList.Add(typeof(AuthoringTestHost).Assembly.Location);
        launch.ArgumentList.Add("--preview");
        launch.ArgumentList.Add(projectDirectory);
        return launch;
    }
}
