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
    private readonly string m_assembly;
    private readonly string m_dotnet;

    internal EditorExecutable()
    {
        m_assembly = typeof(EditorExecutable).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "Inno.Testing.EditorExecutable").Value!;
        if (!File.Exists(m_assembly))
        {
            throw new FileNotFoundException("The Editor process input does not exist.", m_assembly);
        }
        string hostPath = Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(),
            "..",
            "..",
            "..",
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
        );
        m_dotnet = Path.GetFullPath(hostPath);
    }

    internal (Process process, Task<string> errors) Start(
        bool redirectInput,
        params string[] arguments
    ) {
        var start = new ProcessStartInfo(m_dotnet)
        {
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.Environment["DOTNET_HOST_PATH"] = m_dotnet;
        start.ArgumentList.Add(m_assembly);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        Process process = Process.Start(start) ?? throw new InvalidOperationException("The Editor process did not start.");
        return (process, process.StandardError.ReadToEndAsync());
    }
}
