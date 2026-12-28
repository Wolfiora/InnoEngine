using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Adapter.Audio;
using Inno.Adapter.Default;
using Inno.Adapter.Modules.DotNet;
using Inno.Editor.Application;
using Inno.Editor.ScriptExecution;
using Inno.Engine.Default;
using Inno.Extensibility.Modules;
using Inno.Scripting.Execution;
#if INNO_HOST_MACOS_ARM64
using DesktopComposition = Inno.Editor.MacOSArm64.MacOSArm64EditorComposition;
#elif INNO_HOST_WINDOWS_X64
using DesktopComposition = Inno.Editor.WindowsX64.WindowsX64EditorComposition;
#endif

namespace InnoEngine.Editor;

internal sealed class EditorExecutionEntry
{
    internal static EditorExecutionWorkerLaunch launch { get; } = new(
        typeof(Program).Module.ModuleVersionId,
        CreateStartInfo,
        startsAhead: true
    );

    internal int Run(
        string projectDirectory,
        CancellationToken cancellationToken
    ) {
        using var presentation = new DesktopComposition.ExecutionPresentation();
        AudioBackendCatalog audio = DefaultAdapterCatalog.CreateStandardAudioCatalog();
        new EditorScriptExecution().Run(
            launch.productBuildID,
            projectDirectory,
            DesktopComposition.CreateEngineHost,
            CreateModuleSource,
            DesktopComposition.CreateExecutionRendering,
            (
                identity,
                size,
                channel
#if INNO_HOST_WINDOWS_X64
            ) => presentation.Create(
                identity.sessionID,
                identity.generation,
                size,
                bytes => channel.WritePresentationAsync(bytes, cancellationToken)
            ),
#else
            ) => presentation.Create(identity.sessionID, identity.generation, size),
#endif
            createPlayAudio: (
                session,
                settings
            ) => DefaultEngine.CreateAudioBackend(
                () => audio.CreateDevice(AudioBackendID.miniAudio, default),
                settings
            ),
            createUI: DefaultAdapterCatalog.CreateStandardUIBackend,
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
        editorSharedAssemblies = DesktopComposition.editorSharedAssemblies,
        managedDependencyNames = module.managedDependencies
    };
}
