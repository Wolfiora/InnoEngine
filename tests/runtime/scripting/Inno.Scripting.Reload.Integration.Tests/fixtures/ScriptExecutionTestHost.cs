using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Editor.ScriptExecution;
using Inno.Runtime;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

internal static class ScriptExecutionTestHost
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

    private static async Task<int> Main(string[] arguments)
    {
        if (arguments.Length == 0 || arguments[^1] != ScriptExecutionWorker.ARGUMENT)
        {
            return 2;
        }
        if (arguments is ["--load-closure", string project, ScriptExecutionWorker.ARGUMENT])
        {
            await EditorScriptExecution.RunAsync(
                buildID,
                project,
                CreateHost,
                static (
                    module,
                    directory
                ) => new DotNetModuleSource
                {
                    artifactRootDirectory = Path.Combine(directory, "Modules"),
                    moduleName = module.name,
                    mainAssemblyPath = Path.Combine(directory, module.primary)
                },
                CancellationToken.None
            );
            return 0;
        }
        bool unresponsive = arguments is ["--hang-after-ready", ..];
        await ScriptExecutionWorker.RunAsync(buildID, ServeAsync);
        return 0;

        async Task ServeAsync(
            ScriptExecutionIdentity identity,
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            var ready = new byte[sizeof(int) + sizeof(long)];
            BinaryPrimitives.WriteInt32LittleEndian(ready, Environment.ProcessId);
            BinaryPrimitives.WriteInt64LittleEndian(ready.AsSpan(sizeof(int)), identity.generation);
            await channel.WriteAsync(ready, cancellationToken);
            if (unresponsive)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return;
            }
            _ = await channel.ReadAsync(cancellationToken);
        }
    }
}
