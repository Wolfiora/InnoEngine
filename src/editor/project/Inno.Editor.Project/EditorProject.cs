using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Build;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Plugins.Authoring;
using Inno.Runtime;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Project;

/// <summary>
/// Owns the authoring-only asset, Plugin, and project-settings services composed by the Editor process.
/// </summary>
public sealed class EditorProject : IScriptExecutionProject, IDisposable
{
    private readonly LifetimeScope m_resources;
    private readonly EditorExecutionContent m_executionContent;
    private bool m_disposed;

    private EditorProject(
        LifetimeScope resources,
        string projectDirectory,
        ProjectSettingsStore settings,
        AssetPipeline assets,
        IdentityAllocator identities,
        PluginEnvironment plugins,
        ScriptCompiler compiler,
        SerializationRegistry serialization
    ) {
        m_resources = resources;
        m_executionContent = resources.Own(new EditorExecutionContent(projectDirectory, assets, serialization));
        this.projectDirectory = projectDirectory;
        this.settings = settings;
        this.assets = assets;
        this.identities = identities;
        this.plugins = plugins;
        this.compiler = compiler;
    }

    /// <summary>
    /// Gets the normalized project directory whose exclusive write lease this owner holds.
    /// </summary>
    public string projectDirectory { get; }

    /// <summary>
    /// Gets the borrowed authoring asset pipeline, valid until this owner retires.
    /// </summary>
    public AssetPipeline assets { get; }

    /// <summary>
    /// Gets the asset identity allocator owned by this project.
    /// </summary>
    public IdentityAllocator identities { get; }

    /// <summary>
    /// Gets the selected plugin environment used by the Editor authoring pipeline.
    /// </summary>
    public PluginEnvironment plugins { get; }

    /// <summary>
    /// Gets the project compiler; its in-flight work must finish before this owner is disposed.
    /// </summary>
    public ScriptCompiler compiler { get; }

    /// <summary>
    /// Gets the borrowed project settings store.
    /// </summary>
    public ProjectSettingsStore settings { get; }

    /// <summary>
    /// Validates and lends the current runtime content pack to one Editor execution candidate.
    /// </summary>
    /// <typeparam name="TResult">
    /// The result of consuming the pack.
    /// </typeparam>
    /// <param name="consume">
    /// Copies the immutable pack into the candidate's own leased generation directory.
    /// The path remains borrowed until this callback completes.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation or copying.
    /// </param>
    /// <returns>
    /// The result returned by the candidate owner.
    /// </returns>
    /// <remarks>
    /// Start on the project owner thread. Await completion before replacing or disposing the project.
    /// </remarks>
    public Task<TResult> UseRuntimeContentPackAsync<TResult>(
        Func<string, CancellationToken, Task<TResult>> consume,
        CancellationToken cancellationToken = default
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_executionContent.UseAsync(consume, cancellationToken);
    }

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_resources.Dispose();
        m_disposed = true;
    }

    /// <summary>
    /// Advances plugin discovery and asset reconciliation on the owning editor thread.
    /// </summary>
    public void Update() => Update(allowPluginRefresh: true);

    /// <summary>
    /// Advances asset reconciliation and, when allowed, processes pending Plugin source changes.
    /// </summary>
    /// <param name="allowPluginRefresh">
    /// Whether the Editor currently permits publishing a Plugin generation.
    /// </param>
    public void Update(bool allowPluginRefresh)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (allowPluginRefresh)
        {
            plugins.Update();
        }
        assets.Update();
    }

    /// <summary>
    /// Opens shared authoring services after acquiring exclusive project write ownership.
    /// </summary>
    /// <param name="projectDirectory">
    /// The project root containing Assets, Plugins and Library.
    /// </param>
    /// <param name="engineHost">
    /// The borrowed metadata-configured engine, which must outlive this project.
    /// </param>
    /// <param name="dotnetHost">
    /// The explicit SDK executable used by formal script compilation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before acquiring project ownership.
    /// </param>
    /// <returns>
    /// The independently owned project. Dispose it after sessions and compilation have retired.
    /// </returns>
    /// <exception cref="TimeoutException">
    /// Another editor process already owns this project's write lease.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Startup was canceled before ownership transfer.
    /// </exception>
    public static EditorProject Open(
        string projectDirectory,
        EngineHost engineHost,
        string dotnetHost,
        CancellationToken cancellationToken = default
    ) => Open(projectDirectory, engineHost, dotnetHost, null, cancellationToken);

    /// <summary>
    /// Opens an editor project with the host's compiler for interactive presentation scripts.
    /// </summary>
    /// <param name="projectDirectory">
    /// The project root containing Assets, Plugins and Library.
    /// </param>
    /// <param name="engineHost">
    /// The borrowed metadata-configured engine, which must outlive this project.
    /// </param>
    /// <param name="dotnetHost">
    /// The explicit SDK executable used by formal script compilation.
    /// </param>
    /// <param name="presentationCompiler">
    /// The optional host compiler for marked Editor presentation assemblies.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before acquiring project ownership.
    /// </param>
    /// <returns>
    /// The independently owned project. Dispose it after sessions and compilation have retired.
    /// </returns>
    /// <seealso cref="Open(string, EngineHost, string, CancellationToken)"/>
    public static EditorProject Open(
        string projectDirectory,
        EngineHost engineHost,
        string dotnetHost,
        IScriptPresentationCompiler? presentationCompiler,
        CancellationToken cancellationToken
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(engineHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(dotnetHost);
        cancellationToken.ThrowIfCancellationRequested();
        Logger log = engineHost.logs.CreateLogger<EditorProject>();
        string projectRoot = Path.GetFullPath(projectDirectory);
        string assetRoot = Path.Combine(projectRoot, "Assets");
        string pluginRoot = Path.Combine(projectRoot, "Plugins");
        string libraryRoot = Path.Combine(projectRoot, "Library");

        var identities = new IdentityAllocator();
        var resources = new LifetimeScope();
        try
        {
            _ = resources.Own(
                FileLease.AcquireAsync(
                    Path.Combine(libraryRoot, "Editor", "project.lock"),
                    TimeSpan.Zero,
                    cancellationToken
                ).AsTask().GetAwaiter().GetResult()
            );
            Directory.CreateDirectory(assetRoot);
            Directory.CreateDirectory(pluginRoot);
            var pluginSources = new PluginSourceService(engineHost.serialization, pluginRoot, libraryRoot);
            PluginScanResult pluginScan = pluginSources.Scan();
            AssetPipelineOptions defaultOptions = AssetPipelineOptions.Create(assetRoot, libraryRoot);
            AssetSourceMount projectMount = defaultOptions.sourceMounts!.Single(
                static mount => mount.id == AssetSourceID.project
            );
            AssetPipeline assets = resources.Own(
                new AssetPipeline(
                    engineHost.modules,
                    engineHost.types,
                    engineHost.serialization,
                    identities,
                    engineHost.diagnostics,
                    engineHost.logs,
                    defaultOptions with
                    {
                        deferUnavailableExtensions = true,
                        sourceMounts =
                        [
                            projectMount,
                            .. PluginSourceService.GetActivatableMounts(pluginScan)
                        ]
                    }
                )
            );
            ProjectSettingsStore settings = resources.Own(
                new ProjectSettingsStore(
                    new FileByteDocumentStore(Path.GetFullPath(Path.Combine(projectRoot, SettingsFileNames.PROJECT))),
                    engineHost.types,
                    engineHost.serialization,
                    ProjectID.FromName(new DirectoryInfo(projectRoot).Name),
                    AssetSerializationContext.Create(assets)
                )
            );
            PluginEnvironment plugins = resources.Own(
                new PluginEnvironment(
                    assets,
                    settings,
                    engineHost.serialization,
                    pluginRoot,
                    libraryRoot,
                    pluginScan,
                    engineHost.modules.generations
                )
            );
            foreach (PluginDiagnostic diagnostic in plugins.discovery.diagnostics)
            {
                log.Write(
                    LogLevel.Warn,
                    "Plugin source '{0}' was excluded from the active candidate: {1}",
                    [diagnostic.sourcePath, diagnostic.message]
                );
            }
            ScriptCompiler compiler = resources.Own(
                new ScriptCompiler(
                    new ScriptCompilerOptions
                    {
                        projectRootDirectory = projectRoot,
                        compilationEnvironment = new SdkScriptCompilationEnvironment(dotnetHost, projectRoot),
                        workerHost = presentationCompiler is null ? null : dotnetHost,
                        presentationCompiler = presentationCompiler
                    },
                    assets,
                    plugins
                )
            );
            compiler.Prewarm();
            return new EditorProject(resources, projectRoot, settings, assets, identities, plugins, compiler, engineHost.serialization);
        }
        catch
        {
            resources.Dispose();
            throw;
        }
    }
}
