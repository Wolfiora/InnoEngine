using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Adapts the Avalonia SDK's resource and XAML compilation tasks to Editor script emission.
/// </summary>
public sealed class AvaloniaScriptPresentationCompiler : IScriptPresentationCompiler
{
    private static readonly string TASKS_PATH = Path.Combine(
        Path.GetDirectoryName(typeof(AvaloniaScriptPresentationCompiler).Assembly.Location)!,
        "ScriptPresentation",
        "Avalonia.Build.Tasks.dll"
    );

    private readonly PathBoundary m_paths = new();
    private readonly string m_dotnetHost;
    private readonly ToolchainEnvironment m_toolchain = new();
    private readonly DotNetSdkEnvironment m_sdk = new();
    private readonly Lazy<string> m_fingerprint;

    /// <summary>
    /// Creates a host compiler that uses the same SDK executable as the Editor scripting session.
    /// </summary>
    /// <param name="dotnetHost">
    /// The selected .NET SDK executable.
    /// </param>
    public AvaloniaScriptPresentationCompiler(string dotnetHost)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dotnetHost);
        m_dotnetHost = dotnetHost;
        this.referencePaths = hostAssemblies.Select(static assembly => assembly.Location).ToArray();
        m_fingerprint = new Lazy<string>(GetFingerprint);
    }

    /// <summary>
    /// Gets the exact host-owned Avalonia assemblies shared with presentation scripts.
    /// </summary>
    public static IReadOnlyList<Assembly> hostAssemblies { get; } =
    [
        typeof(StyledElement).Assembly,
        typeof(UserControl).Assembly,
        typeof(Binding).Assembly,
        typeof(AvaloniaXamlLoader).Assembly
    ];

    /// <inheritdoc/>
    public string fingerprint => m_fingerprint.Value;

    /// <inheritdoc/>
    public IReadOnlyList<string> referencePaths { get; }

    /// <inheritdoc/>
    public IReadOnlyList<string> sourceExtensions { get; } = [".axaml"];

    /// <inheritdoc/>
    public async ValueTask<ScriptPresentationResource?> PrepareAsync(
        string stagingDirectory,
        IReadOnlyDictionary<string, string> sources,
        CancellationToken cancellationToken
    ) {
        if (sources.Count == 0)
        {
            return null;
        }
        string sourceRoot = Path.Combine(stagingDirectory, "Markup");
        Directory.CreateDirectory(sourceRoot);
        var items = new List<XElement>(sources.Count);
        foreach ((string relativePath, string source) in sources)
        {
            string sourcePath = m_paths.Resolve(sourceRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
            await File.WriteAllTextAsync(sourcePath, source, cancellationToken).ConfigureAwait(false);
            items.Add(
                new XElement(
                    "Markup",
                    new XAttribute("Include", EscapeMsBuild(sourcePath)),
                    new XElement("Link", EscapeMsBuild(relativePath))
                )
            );
        }
        string resourcePath = Path.Combine(stagingDirectory, "resources.bin");
        const string TASK = "GenerateAvaloniaResourcesTask";
        await RunTaskAsync(
            stagingDirectory,
            items,
            new XElement(
                TASK,
                new XAttribute("Output", EscapeMsBuild(resourcePath)),
                new XAttribute("Root", EscapeMsBuild(sourceRoot)),
                new XAttribute("Resources", "@(Markup)"),
                new XAttribute("ReportImportance", "Normal")
            ),
            cancellationToken
        ).ConfigureAwait(false);
        return new ScriptPresentationResource("!AvaloniaResources", resourcePath);
    }

    /// <inheritdoc/>
    public async ValueTask CompleteAsync(
        string assemblyPath,
        IReadOnlyList<string> referencePaths,
        CancellationToken cancellationToken
    ) {
        string directory = Path.GetDirectoryName(assemblyPath)!;
        IEnumerable<XElement> items = referencePaths
            .Where(File.Exists)
            .Select(static path => new XElement("ReferencePath", new XAttribute("Include", EscapeMsBuild(path))))
            .Append(
                new XElement(
                    "AssemblyPath",
                    new XAttribute("Include", EscapeMsBuild(assemblyPath)),
                    new XElement("AvaloniaCompileOutput", EscapeMsBuild(assemblyPath))
                )
            );
        await RunTaskAsync(
            directory,
            items,
            new XElement(
                "CompileAvaloniaXamlTask",
                new XAttribute("AssemblyFile", "@(AssemblyPath)"),
                new XAttribute("References", "@(ReferencePath)"),
                new XAttribute("ProjectDirectory", EscapeMsBuild(Path.Combine(directory, "Markup"))),
                new XAttribute("ReportImportance", "Normal")
            ),
            cancellationToken
        ).ConfigureAwait(false);
    }

    private async Task RunTaskAsync(
        string directory,
        IEnumerable<XElement> items,
        XElement task,
        CancellationToken cancellationToken
    ) {
        string project = Path.Combine(directory, "Markup.proj");
        new XDocument(
            new XElement(
                "Project",
                new XElement(
                    "UsingTask",
                    new XAttribute("TaskName", task.Name.LocalName),
                    new XAttribute("AssemblyFile", EscapeMsBuild(TASKS_PATH))
                ),
                new XElement("ItemGroup", items),
                new XElement("Target", new XAttribute("Name", "CompileMarkup"), task)
            )
        ).Save(project);
        using var output = new StringWriter();
        using var errors = new StringWriter();
        try
        {
            await m_toolchain.RunAsync(
                m_dotnetHost,
                ["msbuild", project, "-nologo", "-nodeReuse:false", "-target:CompileMarkup"],
                directory,
                m_sdk.Create(m_dotnetHost),
                output,
                errors,
                cancellationToken
            ).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidOperationException($"Avalonia markup compilation failed.\n{output}{errors}", exception);
        }
    }

    private string GetFingerprint()
    {
        using FileStream tasks = File.OpenRead(TASKS_PATH);
        return string.Join(
            ':',
            hostAssemblies.Select(static assembly => assembly.ManifestModule.ModuleVersionId.ToString("N"))
                .Append(typeof(AvaloniaScriptPresentationCompiler).Module.ModuleVersionId.ToString("N"))
                .Append(Convert.ToHexString(SHA256.HashData(tasks)))
        );
    }

    private static string EscapeMsBuild(string value)
        => string.Concat(
            value.Select(static character => (
                "%$@'();?*".Contains(character) ? $"%{(int)character:X2}" : character.ToString()
            ))
        );
}
