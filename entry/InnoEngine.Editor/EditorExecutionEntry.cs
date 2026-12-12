using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Editor.Application;
using Inno.Editor.ScriptExecution;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Scripting.Execution;
#if INNO_HOST_MACOS_ARM64
using Inno.Editor.MacOSArm64;
#elif INNO_HOST_WINDOWS_X64
using Inno.Editor.WindowsX64;
#endif

namespace InnoEngine.Editor;

internal static class EditorExecutionEntry
{
    internal static EditorExecutionWorkerLaunch launch { get; } = new(typeof(Program).Module.ModuleVersionId, CreateStartInfo);

    internal static int Run(
        string projectDirectory,
        CancellationToken cancellationToken
    ) {
        EditorScriptExecution.Run(
            launch.productBuildID,
            projectDirectory,
            CreateHost,
            CreateModuleSource,
#if INNO_HOST_MACOS_ARM64
            MacOSArm64EditorComposition.CreateExecutionRendering,
#elif INNO_HOST_WINDOWS_X64
            WindowsX64EditorComposition.CreateExecutionRendering,
#endif
            cancellationToken: cancellationToken
        );
        return 0;
    }

    private static ProcessStartInfo CreateStartInfo(string projectDirectory)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("The Editor executable path is unavailable.");
        var start = new ProcessStartInfo(executable) { CreateNoWindow = true };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        }
        start.ArgumentList.Add("--script-execution-project");
        start.ArgumentList.Add(projectDirectory);
        return start;
    }

    private static EngineHost CreateHost()
        => new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(Program).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();

    private static IModuleSource CreateModuleSource(
        ScriptExecutionModule module,
        string directory
    ) => new DotNetModuleSource
    {
        artifactRootDirectory = Path.Combine(directory, "Modules"),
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
