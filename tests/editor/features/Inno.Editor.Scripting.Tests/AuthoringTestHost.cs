using System;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Editor.ScriptExecution;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

internal sealed class AuthoringTestHost
{
    public static int Main(string[] arguments)
    {
        var entry = new AuthoringTestHost();
        if (arguments is ["--preview", string project, ScriptExecutionWorker.ARGUMENT])
        {
            new EditorScriptExecution().Run(
                typeof(AuthoringTestHost).Module.ModuleVersionId,
                project,
                entry.CreateHost,
                entry.CreateModuleSource,
                cancellationToken: CancellationToken.None
            );
            return 0;
        }
        if (arguments is ["--plugin", string pluginProject, string scenario, ScriptExecutionWorker.ARGUMENT])
        {
            var probe = new PluginExecutionWorker(pluginProject, scenario, entry.CreateHost, entry.CreateModuleSource);
            return probe.Run();
        }
        if (arguments is ["--script-compiler", string compilerProject])
        {
            new ScriptCompilerWorker(compilerProject, static _ => throw new NotSupportedException()).RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        return arguments is ["--script-authoring", string directory] ? entry.Run(directory, CancellationToken.None) : 1;
    }

    internal int Run(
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
            new EditorAuthoringModules(host, directory),
            cancellationToken
        );
        return 0;
    }

    private EngineHost CreateHost()
        => new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(ScriptingFixture).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();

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
