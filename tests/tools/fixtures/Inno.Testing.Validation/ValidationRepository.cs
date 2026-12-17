using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;
using Inno.Tooling.Validation;

namespace Inno.Testing.Validation;

public sealed class ValidationRepository : IDisposable
{
    private static readonly object DIAGNOSTIC_GATE = new();

    private readonly PathBoundary m_paths = new();

    private readonly string m_root = Path.Combine(
        new PhysicalPathResolver().Resolve(Path.GetTempPath()),
        "InnoValidation",
        Guid.NewGuid().ToString("N")
    );

    private readonly bool m_diagnosticsEnabled = string.Equals(
        Environment.GetEnvironmentVariable("INNO_VALIDATION_DIAGNOSTICS"),
        "1",
        StringComparison.Ordinal
    );

    private readonly string? m_diagnosticID;

    private readonly string m_dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
                                       ?? Path.Combine(
                                           Environment.GetEnvironmentVariable("DOTNET_ROOT")
                                           ?? throw new InvalidOperationException("The test requires its selected SDK host."),
                                           OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
                                       );

    public ValidationRepository(
        string? source = null,
        Action<ValidationRepository>? initialize = null
    ) {
        m_diagnosticID = m_diagnosticsEnabled ? Guid.NewGuid().ToString("N") : null;
        if (m_diagnosticsEnabled)
        {
            Diagnostic("fixture-start", $"source={JsonSerializer.Serialize(source)}");
        }
        Directory.CreateDirectory(m_root);
        if (source is not null)
        {
            Git("clone", "--shared", source, ".");
            Git("config", "user.name", "Aaron Liao");
            Git("config", "user.email", "hsuankailiao@gmail.com");
            string[] changed = Git("-C", source, "diff", "--name-only", "HEAD")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string[] added = Git("-C", source, "ls-files", "--others", "--exclude-standard")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            // Pair the isolated checkout with the current tool inputs, including uncommitted layout migrations.
            foreach (string relative in changed.Concat(added).Distinct(StringComparer.Ordinal))
            {
                string original = m_paths.RequireUnlinkedPath(source, Path.Combine(source, relative));
                string destination = m_paths.RequireUnlinkedPath(m_root, PathOf(relative));
                if (File.Exists(original))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(original, destination, overwrite: true);
                }
                else if (File.Exists(destination))
                {
                    File.Delete(destination);
                }
                else if (!Directory.Exists(original) && Directory.Exists(destination)
                         && Git("ls-files", "--stage", "--", relative).StartsWith("160000 ", StringComparison.Ordinal)
                ) {
                    Directory.Delete(destination);
                    Git("update-index", "--remove", "--", relative);
                }
            }
            if (changed.Length != 0 || added.Length != 0)
            {
                Git("add", "--all");
                Git("commit", "-m", "Use the checkout inputs paired with the validation assembly");
            }
            Diagnostic("fixture-ready", "mode=clone");
            return;
        }
        Write(".gitignore", "artifacts/\n**/obj/\n**/bin/\n");
        Write("InnoEngine.sln", "Microsoft Visual Studio Solution File, Format Version 12.00\n");
        Write("Shared.props", "<Project />");
        Write("AGENTS.md", "# Fixture policy\n");
        Write(".agents/rulebook/fixture.md", "---\ntags: [fixture]\n---\n# Test policy\n");
        if (initialize is null)
        {
            Write("src/Example/Example.csproj", Project("<Import Project=\"../../Shared.props\" />"));
            Write("src/Other/Other.csproj", Project());
            Write(
                "tests/Example.Tests/Example.Tests.csproj",
                Project("""
                <PropertyGroup><IsTestProject>true</IsTestProject><InnoValidationLayer>domain</InnoValidationLayer></PropertyGroup>
                <ItemGroup><ProjectReference Include="../../src/Example/Example.csproj" /><InnoValidationInput Include="../../fixtures/plugin.txt" /></ItemGroup>
                """)
            );
            Write("fixtures/plugin.txt", "initial input");
        }
        else
        {
            initialize(this);
        }
        Git("init", "-b", "master");
        Git("config", "user.name", "Aaron Liao");
        Git("config", "user.email", "hsuankailiao@gmail.com");
        Git("add", ".");
        Git("commit", "-m", "Validation fixture baseline");
        Diagnostic("fixture-ready", "mode=initialized");
    }

    public string dotnet => m_dotnet;

    public void Dispose()
    {
        string root = Path.GetFullPath(m_root);
        string parent = Path.Combine(new PhysicalPathResolver().Resolve(Path.GetTempPath()), "InnoValidation")
                        + Path.DirectorySeparatorChar;
        if (!root.StartsWith(parent, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The fixture owner escaped its temporary boundary.");
        }
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (new FileInfo(file).LinkTarget is null)
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
        }
        Directory.Delete(root, recursive: true);
    }

    public string PathOf(string path) => Path.GetFullPath(path, m_root);

    public string BindWorkspace(string value) => value.Replace("${workspace}", m_root, StringComparison.Ordinal);

    public void Write(
        string path,
        string content
    ) {
        string destination = PathOf(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllText(destination, content);
    }

    public string Git(params string[] arguments)
    {
        Stopwatch? diagnosticTimer = m_diagnosticsEnabled ? Stopwatch.StartNew() : null;
        string? serializedArguments = m_diagnosticsEnabled ? JsonSerializer.Serialize(arguments) : null;
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = m_root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        if (m_diagnosticsEnabled)
        {
            Diagnostic("git-start", $"argv={serializedArguments}");
        }
        using Process process = Process.Start(start)!;
        if (m_diagnosticsEnabled)
        {
            Diagnostic("git-started", $"childPid={process.Id} argv={serializedArguments}");
        }
        var error = new StringBuilder();
        process.ErrorDataReceived += (
            _,
            data
        ) => error.AppendLine(data.Data);
        process.BeginErrorReadLine();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (m_diagnosticsEnabled)
        {
            Diagnostic(
                "git-exit",
                $"childPid={process.Id} exitCode={process.ExitCode} elapsedMs={diagnosticTimer?.ElapsedMilliseconds} argv={serializedArguments}"
            );
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(output + error);
        }
        return output.Trim();
    }

    public async Task<JsonDocument> PlanAsync(
        string baseline = "HEAD",
        bool extended = false,
        string configuration = "Debug",
        string? documentationCache = null,
        string? documentationSnapshot = null,
        string? documentationBaseline = null,
        string? profile = null,
        string? nativeDependencies = null,
        string? backendStore = null
    ) {
        Stopwatch? diagnosticTimer = m_diagnosticsEnabled ? Stopwatch.StartNew() : null;
        if (m_diagnosticsEnabled)
        {
            Diagnostic(
                "plan-start",
                $"baseline={JsonSerializer.Serialize(baseline)} configuration={configuration} extended={extended}"
            );
        }
        string output = PathOf("artifacts/plan");
        await ValidationCommand.ExecuteAsync([
            "plan",
            "--engine-root",
            m_root,
            "--dotnet",
            m_dotnet,
            "--base",
            baseline,
            "--output",
            output,
            "--extended",
            extended.ToString(),
            "--configuration",
            configuration,
            ..profile is null ? Array.Empty<string>() : ["--profile", profile],
            ..backendStore is null ? Array.Empty<string>() : ["--backend-store", backendStore],
            ..nativeDependencies is null ? Array.Empty<string>() : ["--native-dependencies", nativeDependencies],
            ..documentationCache is null ? Array.Empty<string>() : ["--docs-cache-root", documentationCache],
            ..documentationSnapshot is null ? Array.Empty<string>() : ["--docs-snapshot", documentationSnapshot],
            ..documentationBaseline is null ? Array.Empty<string>() : ["--docs-base-snapshot", documentationBaseline]
        ]);
        JsonDocument plan = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "plan.json")));
        if (m_diagnosticsEnabled)
        {
            Diagnostic("plan-end", $"elapsedMs={diagnosticTimer?.ElapsedMilliseconds}");
        }
        return plan;
    }

    public Task<int> EvidenceAsync(
        string evidence,
        string plan = "artifacts/plan/plan.json"
    ) => ValidationCommand.ExecuteAsync([
        "evidence",
        "--engine-root",
        m_root,
        "--dotnet",
        m_dotnet,
        "--plan",
        PathOf(plan),
        "--evidence",
        evidence
    ]);

    public Task<int> RunCurrentAsync(
        string output,
        CancellationToken cancellationToken
    ) => ValidationCommand.ExecuteAsync([
        "run",
        "--engine-root",
        m_root,
        "--dotnet",
        m_dotnet,
        "--base",
        "HEAD",
        "--output",
        PathOf(output)
    ], cancellationToken);

    public Task<int> RunAsync(
        string output = "artifacts/run",
        string? evidence = null,
        CancellationToken cancellationToken = default
    ) => ValidationCommand.ExecuteAsync([
        "run",
        "--engine-root",
        m_root,
        "--dotnet",
        m_dotnet,
        "--plan",
        PathOf("artifacts/plan/plan.json"),
        "--output",
        PathOf(output),
        ..evidence is null ? Array.Empty<string>() : ["--evidence", PathOf(evidence)]
    ], cancellationToken);

    public Task BuildAsync(params string[] arguments)
        => SdkAsync(["build", "--disable-build-servers", "-m:1", "-nr:false", ..arguments]);

    public async Task SdkAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(m_dotnet)
        {
            WorkingDirectory = m_root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(await output + await error);
        }
    }

    public void WriteRestoreProbe(string target)
        => Write(
            "src/Example/Example.csproj",
            "<Project><Import Project=\"Sdk.props\" Sdk=\"Microsoft.NET.Sdk\" /><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>"
            + "<Import Project=\"Sdk.targets\" Sdk=\"Microsoft.NET.Sdk\" />" + target + "</Project>"
        );

    public static string[] Owners(JsonDocument document)
        => document.RootElement.GetProperty("owners").EnumerateArray().Select(value => value.GetString()!).ToArray();

    public static string[] Changes(JsonDocument document)
        => document.RootElement.GetProperty("changes").EnumerateArray().Select(value => value.GetString()!).ToArray();

    public static string Project(string content = "")
        => "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings></PropertyGroup>" + content + "</Project>";

    private void Diagnostic(
        string eventName,
        string details
    ) {
        if (!m_diagnosticsEnabled)
        {
            return;
        }
        lock (DIAGNOSTIC_GATE)
        {
            Console.Error.WriteLine(
                $"[ValidationRepository] utc={DateTimeOffset.UtcNow:O} id={m_diagnosticID} event={eventName} parentPid={Environment.ProcessId} root={JsonSerializer.Serialize(m_root)} {details}"
            );
            Console.Error.Flush();
        }
    }
}
