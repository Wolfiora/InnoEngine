using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Filters;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace Inno.Benchmark.Runner;

/// <summary>
/// Runs benchmarks and probes from one executable and records that assembly's identity.
/// </summary>
public sealed class BenchmarkRunner
{
    private readonly Assembly m_assembly;

    /// <summary>
    /// Creates a runner for one benchmark executable.
    /// </summary>
    /// <param name="assembly">
    /// The assembly containing the measured cases and SDK metadata.
    /// </param>
    public BenchmarkRunner(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        m_assembly = assembly;
    }

    /// <summary>
    /// Lists, selects or executes the requested cases.
    /// </summary>
    /// <param name="args">
    /// Command-line arguments supplied to the executable.
    /// </param>
    /// <param name="probes">
    /// Named measurements supported by this executable in addition to its benchmark cases.
    /// </param>
    /// <param name="available">
    /// Optional check for native requirements before running a selected case.
    /// </param>
    /// <returns>
    /// Zero on success, one on failure, two for invalid selection or three for missing prerequisites.
    /// </returns>
    public int Run(
        string[] args,
        IReadOnlyDictionary<string, Action<ProbeReport>>? probes = null,
        Func<bool>? available = null
    ) {
        ArgumentNullException.ThrowIfNull(args);

        try
        {
            return Dispatch(args, probes ?? new Dictionary<string, Action<ProbeReport>>(StringComparer.Ordinal), available);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private int Dispatch(
        string[] args,
        IReadOnlyDictionary<string, Action<ProbeReport>> probes,
        Func<bool>? available
    ) {
        if (args is ["--probe", string probe, string output])
        {
            if (!probes.TryGetValue(probe, out Action<ProbeReport>? measure))
            {
                Console.Error.WriteLine("Unknown probe: " + probe);
                return 2;
            }
            WriteEnvironment(Path.GetFullPath(output) + ".json", args);
            var result = new ProbeReport();
            measure(result);
            result.Write(output);
            return 0;
        }
        if (args is ["--probes"] or ["--probes", _])
        {
            if (probes.Count == 0) return 2;
            string report = Path.GetFullPath(args.Length == 2 ? args[1] : "probes.md");
            foreach (string name in probes.Keys)
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    start.ArgumentList.Add(m_assembly.Location);
                }
                string part = report + "." + name + ".md";
                start.ArgumentList.Add("--probe");
                start.ArgumentList.Add(name);
                start.ArgumentList.Add(part);
                using Process child = Process.Start(start)!;
                child.WaitForExit();
                if (child.ExitCode != 0) return child.ExitCode;
            }
            File.WriteAllText(
                report,
                string.Join(
                    Environment.NewLine,
                    probes.Keys.Select(name => File.ReadAllText(report + "." + name + ".md"))
                )
            );
            return 0;
        }
        Type[] types = m_assembly.GetExportedTypes()
            .Where(static type => type.GetMethods().Any(static method => method.IsDefined(typeof(BenchmarkAttribute))))
            .ToArray();
        string[] cases = types
            .SelectMany(static type => BenchmarkConverter.TypeToBenchmarks(type).BenchmarksCases)
            .Select(GetCaseID)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (cases.Distinct(StringComparer.Ordinal).Count() != cases.Length)
        {
            throw new InvalidOperationException("Duplicate benchmark case ID.");
        }
        if (args is [] or ["--list"])
        {
            foreach (string id in cases)
            {
                Console.WriteLine(id);
            }
            foreach (string name in probes.Keys)
            {
                Console.WriteLine($"probe/{name}");
            }
            return 0;
        }
        if (args.Contains("--list") || args.Contains("--help") || args.Contains("--info"))
        {
            if (args is not (["--list", "flat" or "tree"] or ["--help"] or ["--info"])) return 2;
            BenchmarkSwitcher.FromTypes(types).Run(args);
            return 0;
        }
        string[] requestedArguments = args;
        ManualConfig config = ManualConfig.Create(DefaultConfig.Instance).AddExporter(JsonExporter.Full);
        if (args[0] is "--case" or "--check-case")
        {
            if (args[0] == "--check-case")
            {
                HashSet<string> inventory = cases
                    .Concat(probes.Keys.Select(static name => "probe/" + name))
                    .ToHashSet(StringComparer.Ordinal);
                if (args.Length == 1) return 2;
                foreach (string requested in args.Skip(1))
                {
                    if (!inventory.Contains(requested))
                    {
                        Console.Error.WriteLine("Unknown case: " + requested);
                        return 2;
                    }
                }
                return 0;
            }
            if (args.Length < 2 || !cases.Contains(args[1], StringComparer.Ordinal))
            {
                Console.Error.WriteLine("Unknown case. Use --list to see exact IDs.");
                return 2;
            }
            string id = args[1];
            if (available?.Invoke() == false) return 3;
            config.AddFilter(new SimpleFilter(item => GetCaseID(item) == id));
            args = ["--filter", "*", .. args.Skip(2)];
        }
        int pathIndex = Array.IndexOf(args, "--artifacts");
        if (pathIndex == args.Length - 1) throw new ArgumentException("Expected artifacts path.");
        string artifacts = pathIndex >= 0
                           ? args[pathIndex + 1]
                           : Path.Combine("artifacts", "benchmarks", Guid.NewGuid().ToString("N"));
        if (pathIndex < 0) args = [.. args, "--artifacts", artifacts];
        WriteEnvironment(Path.Combine(artifacts, "environment.json"), requestedArguments);
        Summary[] summaries = BenchmarkSwitcher.FromTypes(types).Run(args, config).ToArray();
        return summaries.Length > 0 && summaries.All(static summary => (
            !summary.HasCriticalValidationErrors && summary.Reports.Any()
            && summary.Reports.All(static report => report.Success && report.ResultStatistics is not null)
        )) ? 0 : 1;
    }

    private void WriteEnvironment(
        string path,
        string[] arguments
    ) {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using Stream binary = File.OpenRead(m_assembly.Location);
        var metadata = new
        {
            binarySha256 = Convert.ToHexString(SHA256.HashData(binary)),
            binaryVersion = m_assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            sdk = m_assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(static item => item.Key == "BenchmarkSdk").Value,
            configuration = m_assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
            runtime = RuntimeInformation.FrameworkDescription,
            platform = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            arguments
        };
        File.WriteAllText(path, JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string GetCaseID(BenchmarkCase item)
        => item.Descriptor.Type.Name + "." + item.Descriptor.WorkloadMethod.Name
           + string.Concat(
               item.Parameters.Items.Select(static parameter => (
                   FormattableString.Invariant($"/{parameter.Name}={parameter.Value}")
               ))
           );
}
