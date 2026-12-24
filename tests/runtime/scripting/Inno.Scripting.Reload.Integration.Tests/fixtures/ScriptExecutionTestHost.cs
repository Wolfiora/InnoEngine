using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Audio.Runtime;
using Inno.Editor.ScriptExecution;
using Inno.Extensibility.Modules;
using Inno.Platform.WindowsX64;
using Inno.Runtime;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

internal sealed class ScriptExecutionTestHost(string[] arguments)
{
    internal static Guid buildID => typeof(ScriptExecutionTestHost).Module.ModuleVersionId;

    internal static EngineHost CreateHost()
        => new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(ScriptExecutionTestHost).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();

    internal static ProcessStartInfo CreateLaunch(params string[] arguments)
    {
        var launch = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            CreateNoWindow = true
        };
        launch.ArgumentList.Add(typeof(ScriptExecutionTestHost).Assembly.Location);
        foreach (string argument in arguments)
        {
            launch.ArgumentList.Add(argument);
        }
        return launch;
    }

    internal static bool IsRunning(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal static int Main(string[] arguments) => new ScriptExecutionTestHost(arguments).Run();

    private int Run()
    {
        if (arguments is ["--script-authoring", string directory])
        {
            using EngineHost host = CreateHost();
            new ScriptAuthoringWorker().Run(
                directory,
                host.modules,
                host.types,
                host.serialization,
                CreateModuleSource,
                new EditorAuthoringModules(host, directory),
                CancellationToken.None
            );
            return 0;
        }
        if (arguments.Length == 0 || arguments[^1] != ScriptExecutionWorker.ARGUMENT)
        {
            return 2;
        }
        if (arguments is [("--load-closure" or "--audition"), string project, ScriptExecutionWorker.ARGUMENT])
        {
            try
            {
                using WindowsX64FrameTiming? timing = OperatingSystem.IsWindows() ? new WindowsX64FrameTiming() : null;
                RunClosure(project, arguments[0] == "--audition");
                return 0;
            }
            catch (Exception failure)
            {
                File.WriteAllText(Path.Combine(project, "worker-failure.log"), failure.ToString());
                return 1;
            }
        }
        bool unresponsive = arguments is ["--hang-after-ready", ..];
        new ScriptExecutionWorker().Run(buildID, Serve);
        return 0;

        void Serve(
            ScriptExecutionIdentity identity,
            ScriptExecutionChannel channel,
            ScriptExecutionChannel recovery,
            CancellationToken cancellationToken
        ) {
            var ready = new byte[sizeof(int) + sizeof(long)];
            BinaryPrimitives.WriteInt32LittleEndian(ready, Environment.ProcessId);
            BinaryPrimitives.WriteInt64LittleEndian(ready.AsSpan(sizeof(int)), identity.generation);
            channel.WriteAsync(ready, cancellationToken).AsTask().GetAwaiter().GetResult();
            if (unresponsive)
            {
                Task.Delay(Timeout.Infinite, cancellationToken).GetAwaiter().GetResult();
                return;
            }
            _ = channel.ReadAsync(cancellationToken).AsTask().GetAwaiter().GetResult();
        }
    }

    private static void RunClosure(
        string project,
        bool audition
    ) => new EditorScriptExecution().Run(
        buildID,
        project,
        CreateHost,
        CreateModuleSource,
        createPlayAudio: audition
                         ? (
                             _,
                             settings
                         ) => new AudioBackend(_ => new AuditionTestDevice(Path.Combine(project, "processed-tone")), settings: settings)
                         : null,
        cancellationToken: CancellationToken.None
    );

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
