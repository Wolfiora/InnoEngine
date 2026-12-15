using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Audio.Runtime;
using Inno.Editor.ProjectTests;
using Inno.Editor.ScriptExecution;
using Inno.Engine.Default;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Application.Tests;

internal sealed class ProjectWorkerHost
{
    public static int Main(string[] arguments)
    {
        var entry = new ProjectWorkerHost();
        return arguments switch
        {
            ["--script-authoring", string directory] => entry.Run(directory, CancellationToken.None),
            ["--script-project-tests", string directory] => entry.RunProjectTests(directory, CancellationToken.None),
            ["--script-execution-project", string directory, EditorScriptExecution.WORKER_ARGUMENT] => entry.RunExecution(directory),
            ["--script-execution-project", string directory, "--audio-retirement-log", string log, EditorScriptExecution.WORKER_ARGUMENT]
                => entry.RunExecution(directory, log),
            _ => 1
        };
    }

    internal static EditorExecutionWorkerLaunch CreateLaunch(
        string dotnetHost,
        string? audioRetirementLog = null
    )
        => new(typeof(ProjectWorkerHost).Module.ModuleVersionId, directory =>
        {
            var start = new ProcessStartInfo(dotnetHost);
            start.ArgumentList.Add(typeof(ProjectWorkerHost).Assembly.Location);
            start.ArgumentList.Add("--script-execution-project");
            start.ArgumentList.Add(directory);
            if (audioRetirementLog is not null)
            {
                start.ArgumentList.Add("--audio-retirement-log");
                start.ArgumentList.Add(audioRetirementLog);
            }
            return start;
        });

    private int RunExecution(
        string directory,
        string? audioRetirementLog = null
    ) {
        MutedAudioDevice? device = null;
        int maxVoices = 0;
        try
        {
            new EditorScriptExecution().Run(
                typeof(ProjectWorkerHost).Module.ModuleVersionId,
                directory,
                CreateHost,
                CreateModuleSource,
                createPlayAudio: (
                    session,
                    settings
                ) =>
                {
                    maxVoices = settings.maxVoices;
                    return DefaultEngine.CreateDeployedAudioSubsystem(session, () => device = new MutedAudioDevice(), () => settings);
                }
            );
        }
        finally
        {
            if (audioRetirementLog is not null && device is not null)
            {
                File.AppendAllText(audioRetirementLog, FormattableString.Invariant($"{maxVoices}:{device.state}{Environment.NewLine}"));
            }
        }
        return 0;
    }

    private int Run(
        string directory,
        CancellationToken cancellationToken
    ) {
        using EngineHost host = CreateHost();
        new ScriptAuthoringWorker().Run(
            directory,
            host.modules,
            host.types,
            host.serialization,
            CreateModuleSource,
            cancellationToken
        );
        return 0;
    }

    private int RunProjectTests(
        string directory,
        CancellationToken cancellationToken
    ) {
        using EngineHost host = CreateHost();
        var worker = new ProjectTestWorker();
        worker.Run(directory, host, new ScriptTestLoader(host.modules, CreateModuleSource), cancellationToken);
        return 0;
    }

    private static EngineHost CreateHost()
        => new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(EditorHostTests).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();

    private static IModuleSource CreateModuleSource(
        ScriptExecutionModule module,
        string directory
    ) => new DotNetModuleSource
    {
        artifactRootDirectory = Path.Combine(directory, "Modules", Environment.ProcessId.ToString()),
        moduleName = module.name,
        mainAssemblyPath = Path.Combine(directory, module.primary),
        domain = module.plugin ? AssemblyDomain.InnoPlugin : AssemblyDomain.InnoScripting,
        scope = module.editor ? AssemblyScope.Editor : AssemblyScope.Runtime,
        preloadAssemblyPaths = module.preload.Select(file => Path.Combine(directory, file)).ToArray(),
        upstreamModuleNames = module.upstream,
        assemblyScopes = module.editorScopes.ToDictionary(
            static entry => entry.Key,
            static entry => entry.Value ? AssemblyScope.Editor : AssemblyScope.Runtime,
            StringComparer.OrdinalIgnoreCase
        ),
        managedDependencyNames = module.managedDependencies
    };
}
