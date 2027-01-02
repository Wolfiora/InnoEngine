using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Cli;
using Inno.Core.Jobs;

namespace InnoEngine.Build;

internal sealed class Program
{
    private readonly BuildApplication m_buildApplication = new();

    private async Task<int> RunAsync(string[] arguments)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (
            _,
            options
        ) =>
        {
            options.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            using IDisposable jobs = JobResourceManager.instance.EnterEntry(cancellation.Token);
            return await m_buildApplication.RunAsync(CreateArguments(arguments), cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return 2;
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static string[] CreateArguments(string[] arguments)
    {
        if (arguments.Length > 0 && arguments[0] is "help" or "--help" or "-h")
        {
            return arguments;
        }
        bool implicitSupport = arguments.Length == 0 || arguments[0].StartsWith("--", StringComparison.Ordinal);
        List<string> result = [implicitSupport ? "support" : arguments[0]];
        result.AddRange(implicitSupport ? arguments : arguments[1..]);
        if (result[0] is not ("support" or "editor" or "clean" or "bindings" or "support-pack" or "shader"))
        {
            return result.ToArray();
        }
        string target = ReadDevelopmentTarget();
        int scope = result.IndexOf("--scope");
        bool allCaches = result[0] == "clean" && scope >= 0 && scope + 1 < result.Count && result[scope + 1] == "cache";
        if (!allCaches && result[0] != "bindings")
        {
            AddDefault(result, "--target", target);
        }
        AddDefault(result, "--tools-target", target);
        string configuration = typeof(Program).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        AddDefault(result, "--configuration", result[0] is "support" or "editor" or "clean" ? configuration : "Release");
        return result.ToArray();
    }

    private static string ReadDevelopmentTarget()
    {
        foreach (AssemblyMetadataAttribute metadata in typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (metadata.Key == "Inno.Build.DevelopmentTarget" && !string.IsNullOrWhiteSpace(metadata.Value))
            {
                return metadata.Value;
            }
        }
        throw new PlatformNotSupportedException("No build host is registered for the selected SDK.");
    }

    private static void AddDefault(
        List<string> arguments,
        string name,
        string value
    ) {
        if (arguments.Contains(name))
        {
            return;
        }
        arguments.Add(name);
        arguments.Add(value);
    }

    private static Task<int> Main(string[] arguments) => new Program().RunAsync(arguments);
}
