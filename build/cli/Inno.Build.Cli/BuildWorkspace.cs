using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Build;
using Inno.Build.Composition;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Settings;
using Inno.Extensibility.Modules;
using Inno.Plugins.Authoring;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Compiler;

namespace Inno.Build.Cli;

internal sealed class BuildWorkspace : IDisposable
{
    private readonly BuildComposition m_buildComposition = new();
    private readonly AssetSample m_assetSample = new();
    private readonly ProcessDirectoryStore m_directories = new();
    private readonly AtomicDirectory m_atomicDirectory = new();
    private readonly EngineHost m_engine;
    private readonly ProjectSettingsStore m_settings;
    private readonly AssetPipeline m_assets;
    private readonly PluginEnvironment m_plugins;
    private readonly ScriptCompiler m_compiler;
    private readonly string m_projectDirectory;

    private BuildWorkspace(
        EngineHost engine,
        ProjectSettingsStore settings,
        AssetPipeline assets,
        PluginEnvironment plugins,
        ScriptCompiler compiler,
        string projectDirectory
    ) {
        m_engine = engine;
        m_settings = settings;
        m_assets = assets;
        m_plugins = plugins;
        m_compiler = compiler;
        m_projectDirectory = projectDirectory;
    }

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public void Dispose()
    {
        m_plugins.Dispose();
        m_assets.Dispose();
        m_settings.Dispose();
        m_engine.Dispose();
    }

    internal ProjectID projectID => m_settings.projectID;

    internal BuildPipeline CreatePipeline(
        BuildCompositionContext context,
        string supportPackRoot,
        ToolRunner tools
    ) => m_buildComposition.CreatePipeline(context, m_engine, m_assets, m_plugins, m_settings, m_compiler, supportPackRoot, tools);

    internal AssetPath ImportSample(
        AssetPath source,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        AssetSampleImportTransaction import = m_assets.PrepareSampleImport(source);
        try
        {
            while (!import.Advance())
            {
                cancellationToken.ThrowIfCancellationRequested();
                Thread.Sleep(1);
            }
            import.BeginValidation(async (
                sources,
                cancellationToken
            ) =>
            {
                ScriptCompilationResult result = await m_compiler.CompileAuthoringGenerationAsync(
                    sourceSnapshot: sources,
                    cancellationToken: cancellationToken
                ).ConfigureAwait(false);
                if (!result.success)
                {
                    throw new InvalidOperationException(
                        "Sample script preflight failed:" + Environment.NewLine
                        + string.Join(
                            Environment.NewLine,
                            result.diagnostics.Select(static diagnostic => diagnostic.message)
                        )
                    );
                }
            });
            while (!import.isValidationComplete)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Thread.Sleep(1);
            }
            cancellationToken.ThrowIfCancellationRequested();
            import.Commit();
            return import.target;
        }
        finally
        {
            new RetirementBarrier("CLI sample import").Wait(import.Dispose);
        }
    }

    internal string ExportProjectScripts(
        string outputDirectory,
        bool generateIdeProjects,
        bool includePluginAssemblies,
        CancellationToken cancellationToken
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ScriptCompilationResult result = m_compiler.CompileAuthoringGenerationAsync(cancellationToken: cancellationToken)
            .GetAwaiter()
            .GetResult();
        if (!result.success)
        {
            throw new InvalidOperationException(
                "Project script compilation failed:" + Environment.NewLine
                + string.Join(Environment.NewLine, result.diagnostics.Select(static diagnostic => diagnostic.message))
            );
        }
        if (generateIdeProjects)
        {
            m_compiler.GenerateProjectFiles();
        }
        cancellationToken.ThrowIfCancellationRequested();
        string[] assemblies = result.moduleDeployments
            .Where(request => (
                request.domain == AssemblyDomain.InnoScripting
                || includePluginAssemblies && request.domain == AssemblyDomain.InnoPlugin
            ))
            .SelectMany(static request => new[] { request.mainAssemblyPath }.Concat(request.preloadAssemblyPaths))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string destination = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using ProcessOwnedDirectory stagingOwner = m_directories.CreateAsync(Path.GetDirectoryName(destination)!, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        string staging = stagingOwner.directory;
        try
        {
            foreach (string assembly in assemblies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Copy(assembly, Path.Combine(staging, Path.GetFileName(assembly)));
                string symbols = Path.ChangeExtension(assembly, ".pdb");
                if (File.Exists(symbols))
                {
                    File.Copy(symbols, Path.Combine(staging, Path.GetFileName(symbols)));
                }
            }
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                m_atomicDirectory.Install(staging, destination);
            }
            catch (DirectoryCleanupException cleanupFailure)
            {
                Console.Error.WriteLine(cleanupFailure.Message);
            }
        }
        finally
        {
            stagingOwner.Dispose();
        }
        return destination;
    }

    internal BuildProfile LoadGameProfile(
        string? path,
        BuildTargetID defaultTarget
    ) {
        if (!string.IsNullOrWhiteSpace(path))
        {
            string profilePath = Path.GetFullPath(path, m_projectDirectory);
            BuildProfile profile = new BuildProfileStore(profilePath, m_engine.serialization).Load();
            profile.applicationId = projectID.value;
            return profile;
        }

        var defaults = new BuildSettings(
            Path.GetFileName(Path.TrimEndingDirectorySeparator(m_projectDirectory)),
            FindDefaultStartupScene(),
            defaultTarget
        );
        var settings = new BuildSettingsStore(
            Path.Combine(m_projectDirectory, SettingsFileNames.BUILD),
            m_engine.serialization,
            defaults
        );
        return settings.Load().CreateGameProfile(projectID);
    }

    private string FindDefaultStartupScene()
    {
        foreach (AssetFileEntry entry in m_assets.GetFileSystemEntries(includeDirectories: false)
            .Where(static entry => entry.source == new AssetSourceID())
            .Where(entry => !m_assetSample.IsRuntimeExcluded(entry.assetPath, isDirectory: false))
            .OrderBy(static entry => entry.assetPath.localPath, StringComparer.Ordinal)
        ) {
            if (m_assets.TryGetAssetType(entry.assetPath, out Type? type) && type == typeof(SceneAsset))
            {
                return entry.assetPath.ToString();
            }
        }
        return string.Empty;
    }

    internal sealed class Factory
    {
        internal BuildWorkspace Open(
            string projectDirectory,
            string dotnetHost,
            CancellationToken cancellationToken
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            string projectRoot = Path.GetFullPath(projectDirectory);
            string assetsRoot = Path.Combine(projectRoot, "Assets");
            string pluginsRoot = Path.Combine(projectRoot, "Plugins");
            string libraryRoot = Path.Combine(projectRoot, "Library");
            if (!Directory.Exists(assetsRoot))
            {
                throw new DirectoryNotFoundException($"Project Assets directory '{assetsRoot}' does not exist.");
            }
            Directory.CreateDirectory(pluginsRoot);
            Directory.CreateDirectory(libraryRoot);

            EngineHost? engine = null;
            ProjectSettingsStore? settings = null;
            AssetPipeline? assets = null;
            PluginEnvironment? plugins = null;
            try
            {
                engine = new EngineHostBuilder()
                    .UseMetadataSources(
                        new DotNetAssemblyCatalogSource(typeof(BuildWorkspace).Assembly),
                        new ReflectionTypeCatalogSource(),
                        new ReflectionSerializationMetadataSource()
                    )
                    .Build();
                var sources = new PluginSourceService(engine.serialization, pluginsRoot, libraryRoot);
                PluginScanResult scan = sources.Scan();
                var options = new AssetPipelineOptions(assetsRoot, libraryRoot);
                AssetSourceMount projectMount = options.sourceMounts!.Single(static mount => (
                    mount.id == new AssetSourceID()
                ));
                assets = new AssetPipeline(
                    engine.modules,
                    engine.types,
                    engine.serialization,
                    new IdentityAllocator(),
                    engine.diagnostics,
                    engine.logs,
                    options with
                    {
                        enableFileSystemWatcher = false,
                        deferUnavailableExtensions = true,
                        sourceMounts =
                        [
                            projectMount,
                            .. scan.mounts
                        ]
                    }
                );
                settings = new ProjectSettingsStore(
                    new FileByteDocumentStore(Path.GetFullPath(Path.Combine(projectRoot, SettingsFileNames.PROJECT))),
                    engine.types,
                    engine.serialization,
                    new ProjectName().Project(new DirectoryInfo(projectRoot).Name),
                    new AssetSerializationContext().Create(assets)
                );
                plugins = new PluginEnvironment(
                    assets,
                    settings,
                    engine.serialization,
                    pluginsRoot,
                    libraryRoot,
                    scan,
                    engine.modules.generations
                );
                if (plugins.discovery.diagnostics.Count != 0
                    || plugins.activePlugins.Count != scan.candidates.Count
                ) {
                    throw new InvalidOperationException(
                        "Installed Plugin activation failed:" + Environment.NewLine
                        + string.Join(
                            Environment.NewLine,
                            plugins.discovery.diagnostics.Select(static diagnostic =>
                                $"{diagnostic.sourcePath}: {diagnostic.message}")
                        )
                    );
                }
                var compiler = new ScriptCompiler(
                    new ScriptCompilerOptions
                    {
                        projectRootDirectory = projectRoot,
                        compilationEnvironment = new SdkScriptCompilationEnvironment(dotnetHost, projectRoot)
                    },
                    assets,
                    plugins
                );
                ActivateAuthoring(engine, plugins, compiler, Path.Combine(libraryRoot, "Build", "Metadata"), cancellationToken);
                engine.generations.Wait();
                assets.CompleteExtensionDiscovery();
                assets.Rescan();
                return new BuildWorkspace(engine, settings, assets, plugins, compiler, projectRoot);
            }
            catch
            {
                plugins?.Dispose();
                assets?.Dispose();
                settings?.Dispose();
                engine?.Dispose();
                throw;
            }
        }

        private IModuleSource CreateScriptModuleSource(
            ScriptModuleDeployment deployment,
            string artifactRootDirectory
        ) => new DotNetModuleSource
        {
            artifactRootDirectory = artifactRootDirectory,
            moduleName = deployment.moduleName,
            mainAssemblyPath = deployment.mainAssemblyPath,
            domain = deployment.domain,
            scope = deployment.scope,
            preloadAssemblyPaths = deployment.preloadAssemblyPaths,
            managedDependencyNames = deployment.managedDependencyNames,
            upstreamModuleNames = deployment.upstreamModuleNames,
            assemblyScopes = deployment.assemblyScopes,
            collectible = true
        };

        private void ActivateAuthoring(
            EngineHost engine,
            PluginEnvironment plugins,
            ScriptCompiler compiler,
            string artifactRootDirectory,
            CancellationToken cancellationToken
        ) {
            // Asset importers and graph extensions belong to the authoring generation, including in a
            // headless build. Compiling only Player scripts would export unresolved/last-good asset state.
            ScriptCompilationResult result = compiler
                .CompileAuthoringGenerationAsync(cancellationToken: cancellationToken)
                .GetAwaiter()
                .GetResult();
            if (!result.success)
            {
                throw new InvalidOperationException(
                    "Build authoring compilation failed:" + Environment.NewLine
                    + string.Join(Environment.NewLine, result.diagnostics.Select(static diagnostic => diagnostic.message))
                );
            }
            using AssemblyReloadSession reload = engine.modules.BeginReload(
                result.moduleDeployments.Select(deployment => CreateScriptModuleSource(deployment, artifactRootDirectory)).ToArray()
            );
            _ = engine.generations.Execute("Build authoring generation", reload, [plugins.CreateReloadChange()]);
        }
    }
}
