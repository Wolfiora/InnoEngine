using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

internal static class ScriptExecutionTestHost
{
    internal static Guid buildID => typeof(ScriptExecutionTestHost).Module.ModuleVersionId;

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
