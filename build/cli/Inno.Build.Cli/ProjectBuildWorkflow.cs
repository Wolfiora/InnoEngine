using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx.Tools;

namespace Inno.Build.Cli;

internal sealed class ProjectBuildWorkflow
{
    private readonly BuildCommand.Parser m_buildCommandParser = new();
    private readonly BuildCommandContext.RootResolver m_buildCommandContextRootResolver = new();
    private readonly BuildComposition m_buildComposition = new();
    private readonly BuildMaintenanceApplication m_buildMaintenanceApplication = new();
    private readonly BuildWorkspace.Factory m_buildWorkspaceFactory = new();
    private readonly StandardBuildEnvironment m_standardBuildEnvironment = new();

    internal async Task<int> RunAsync(
        string[] arguments,
        CancellationToken cancellationToken
    ) {
        BuildCommand command = m_buildCommandParser.Parse(arguments);
        string engineRoot = m_buildCommandContextRootResolver.ResolveEngineRoot(command.engineRoot);
        int exitCode = await ExecuteAsync(command, engineRoot, cancellationToken).ConfigureAwait(false);
        if (exitCode == 0 && command.kind is BuildCommandKind.Game or BuildCommandKind.Plugin)
        {
            try
            {
                await m_buildMaintenanceApplication.CleanAsync(
                    engineRoot,
                    new BuildCachePolicy(),
                    false,
                    false,
                    null,
                    cancellationToken
                ).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                Console.Error.WriteLine($"Project operation succeeded; automatic cache maintenance was deferred: {failure.Message}");
            }
        }
        return exitCode;
    }

    private async Task<int> ExecuteAsync(
        BuildCommand command,
        string engineRoot,
        CancellationToken cancellationToken
    ) {
        if (command.kind is BuildCommandKind.Scripts or BuildCommandKind.ImportSample)
        {
            string dotnet = m_standardBuildEnvironment.ResolveManagedHost(command.dotnetHost);
            using BuildWorkspace authoring = m_buildWorkspaceFactory.Open(command.projectDirectory, dotnet, cancellationToken);
            Console.WriteLine(
                command.kind == BuildCommandKind.Scripts
                ? authoring.ExportProjectScripts(
                    command.outputDirectory,
                    command.generateIdeProjects,
                    command.includePluginAssemblies,
                    cancellationToken
                )
                : authoring.ImportSample(command.sampleSource, cancellationToken).ToString()
            );
            return 0;
        }
        string application = Path.GetDirectoryName(typeof(BuildApplication).Assembly.Location)!;
        BuildCompositionContext context = m_standardBuildEnvironment.Capture(
            application,
            command.toolsTarget,
            command.dotnetHost,
            string.IsNullOrWhiteSpace(command.nativeDependencies) ? null : Path.GetFullPath(command.nativeDependencies, engineRoot)
        );
        using ProductNativeBuildResult products = await m_buildComposition.PrepareNativeAsync(
            context,
            engineRoot,
            command.nativeDependencies,
            cancellationToken
        ).ConfigureAwait(false);
        NativeBuildProduct product = products.Single();
        string extension = context.host.services.executableExtension;
        Dictionary<BgfxTool, string> executables = Enum.GetValues<BgfxTool>().ToDictionary(
            static tool => tool,
            tool => product.files.Single(file => Path.GetFileName(file) == tool.ToString().ToLowerInvariant() + extension)
        );
        string includes = Path.GetDirectoryName(product.files.Single(file => Path.GetFileName(file) == "bgfx_shader.sh"))!;
        var tools = new ToolRunner(executables, includes, context.host.services.workspaces);
        using BuildWorkspace workspace = m_buildWorkspaceFactory.Open(command.projectDirectory, context.dotnetHost, cancellationToken);
        BuildPipeline pipeline = workspace.CreatePipeline(context, command.supportPackRoot, tools);
        var progress = new ConsoleBuildProgress();
        BuildResult result;
        if (command.kind == BuildCommandKind.Game)
        {
            GameBuildRequest request = command.CreateGameRequest(workspace.LoadGameProfile(command.profilePath, command.gameTarget));
            // The command-line host has no UI scheduler. Keep the authoring owner on this thread
            // while preparing external tools, then capture its build snapshot before the first await.
            using PlayerSupportPackLease prepared = pipeline
                .EnsurePlayerSupportPackAsync(
                    request.profile.target,
                    request.profile.managedDeployment,
                    cancellationToken
                )
                .GetAwaiter()
                .GetResult();
            result = await pipeline.BuildGameAsync(request, progress, cancellationToken).ConfigureAwait(false);
        }
        else if (command.kind == BuildCommandKind.Plugin)
        {
            result = await pipeline.BuildPluginAsync(
                command.CreatePluginRequest(workspace.projectID),
                progress,
                cancellationToken
            ).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException("Unknown project build kind.");
        }
        foreach (BuildDiagnostic diagnostic in result.diagnostics)
        {
            Console.Error.WriteLine($"{diagnostic.severity} {diagnostic.code}: {diagnostic.message}");
        }
        if (!result.succeeded)
        {
            return 1;
        }
        Console.WriteLine(result.outputPath);
        return 0;
    }

    private sealed class ConsoleBuildProgress : IProgress<BuildProgress>
    {
        /// <summary>
        /// Writes a build stage update to the command-line host output.
        /// </summary>
        /// <param name="value">
        /// The current stage and normalized completion value.
        /// </param>
        public void Report(BuildProgress value) => Console.Error.WriteLine($"[{value.fraction:P0}] {value.message}");
    }
}
