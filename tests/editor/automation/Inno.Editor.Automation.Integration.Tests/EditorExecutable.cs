using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Inno.Editor.Automation.Integration.Tests;

internal sealed class EditorExecutable
{
    private EditorExecutable() {}

    internal static (Process process, Task<string> errors) Start(
        bool redirectInput,
        params string[] arguments
    ) {
        string assembly = typeof(EditorExecutable).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "Inno.Testing.EditorExecutable").Value!;
        if (!File.Exists(assembly))
        {
            throw new FileNotFoundException("The Editor process input does not exist.", assembly);
        }
        string hostPath = Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(),
            "..",
            "..",
            "..",
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
        );
        string dotnet = Path.GetFullPath(hostPath);
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.Environment["DOTNET_HOST_PATH"] = dotnet;
        start.ArgumentList.Add(assembly);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        Process process = Process.Start(start) ?? throw new InvalidOperationException("The Editor process did not start.");
        return (process, process.StandardError.ReadToEndAsync());
    }
}
