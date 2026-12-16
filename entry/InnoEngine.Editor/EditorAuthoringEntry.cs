using System;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Adapter.Input;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.UI.RmlUi;
using Inno.Editor.ProjectTests;
using Inno.Editor.ScriptExecution;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;
#if INNO_HOST_MACOS_ARM64
using DesktopComposition = Inno.Editor.MacOSArm64.MacOSArm64EditorComposition;
#elif INNO_HOST_WINDOWS_X64
using DesktopComposition = Inno.Editor.WindowsX64.WindowsX64EditorComposition;
#endif

namespace InnoEngine.Editor;

internal sealed class EditorAuthoringEntry
{
    internal int Run(
        string directory,
        CancellationToken cancellationToken
    ) {
        using EngineHost host = DesktopComposition.CreateEngineHost();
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

    internal int RunProjectTests(
        string directory,
        CancellationToken cancellationToken
    ) {
        using EngineHost host = DesktopComposition.CreateEngineHost();
        var worker = new ProjectTestWorker(static () => new EventInputBackend(0), static () => new RmlUiBackend());
        worker.Run(directory, host, new ScriptTestLoader(host.modules, CreateModuleSource), cancellationToken);
        return 0;
    }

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
        editorSharedAssemblies = DesktopComposition.editorSharedAssemblies,
        managedDependencyNames = module.managedDependencies
    };
}
