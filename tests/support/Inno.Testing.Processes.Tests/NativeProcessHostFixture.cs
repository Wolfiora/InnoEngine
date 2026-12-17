using System;
using System.Diagnostics;
using System.Threading;

namespace Inno.Testing.Processes.Tests;

internal sealed class NativeProcessHostFixture(string contract)
{
    private int Run()
    {
        Console.WriteLine("Fixture stdout: " + contract);
        Console.Error.WriteLine("Fixture stderr: " + contract);
        if (contract == "success")
        {
            return 0;
        }
        if (contract == "failure")
        {
            return 3;
        }
        if (contract == "timeout")
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(typeof(NativeProcessHostFixture).Assembly.Location);
            start.ArgumentList.Add("leaf");
            using Process child = Process.Start(start) ?? throw new InvalidOperationException("The child fixture did not start.");
            Console.WriteLine("Child PID: " + child.Id);
        }
        Thread.Sleep(60_000);
        return 4;
    }

    private static int Main(string[] arguments)
        => arguments.Length == 1 ? new NativeProcessHostFixture(arguments[0]).Run() : 2;
}
