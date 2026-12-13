using System;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Application.Tests;

internal sealed class ProjectWorkerHost
{
    public static int Main(string[] arguments)
        => arguments is ["--script-authoring", string directory] ? new ProjectWorkerHost().Run(directory, CancellationToken.None) : 1;

    internal int Run(
        string directory,
        CancellationToken cancellationToken
    ) {
        using EngineHost host = new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(EditorHostTests).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();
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

    private IModuleSource CreateModuleSource(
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
