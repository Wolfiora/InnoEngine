using System;
using System.Threading.Tasks;

namespace Inno.Scripting.Compiler.Tests;

internal sealed class CompilerTestHost(string[] arguments)
{
    public static Task<int> Main(string[] arguments) => new CompilerTestHost(arguments).RunAsync();

    private async Task<int> RunAsync()
    {
        if (arguments is ["--script-compiler", string directory])
        {
            var worker = new ScriptCompilerWorker(directory, static _ => throw new NotSupportedException());
            await worker.RunAsync();
            return 0;
        }
        if (arguments is ["--script-authoring", string project])
        {
            var server = new ScriptRoleServer(ScriptWorkerRole.Authoring, project);
            await server.RunAsync(async (
                _,
                payload,
                token
            ) =>
            {
                if (payload.Length == 0)
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), token);
                }
                return payload;
            });
            return 0;
        }
        return 1;
    }
}
