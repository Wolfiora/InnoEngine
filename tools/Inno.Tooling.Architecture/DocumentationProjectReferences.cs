using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Inno.Build.Toolchains;

namespace Inno.Tooling.Architecture;

internal sealed class DocumentationProjectReferences
{
    private readonly ManagedProjectGraphCapture m_managedProjectGraphCapture = new();
    private readonly string m_root;
    private readonly string m_configuration;
    private readonly string m_dotnetHost;
    private readonly string? m_target;
    private readonly string? m_artifactsPath;
    private readonly IReadOnlySet<string>? m_selectedProjects;
    private readonly Dictionary<string, string>? m_selectedProperties;
    private readonly Dictionary<string, CSharpCompilation> m_compilations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string[]> m_sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> m_outputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, JsonElement> m_snapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FrozenReference> m_frozenReferences = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<MetadataReference>? m_frameworkReferences;

    internal DocumentationProjectReferences(
        string root,
        string configuration,
        string dotnetHost,
        string? target = null,
        string? artifactsPath = null,
        IReadOnlySet<string>? selectedProjects = null,
        string? sdkSnapshot = null
    ) {
        if (!Path.IsPathFullyQualified(dotnetHost) || !File.Exists(dotnetHost))
        {
            throw new ArgumentException(
                "Documentation SDK inspection requires an existing absolute dotnet executable.",
                nameof(dotnetHost)
            );
        }
        m_root = root;
        m_configuration = configuration;
        m_dotnetHost = dotnetHost;
        m_target = target;
        m_artifactsPath = artifactsPath;
        m_selectedProjects = selectedProjects;
        if (sdkSnapshot is not null)
        {
            using JsonDocument graph = JsonDocument.Parse(sdkSnapshot);
            if (graph.RootElement.ValueKind != JsonValueKind.Array || graph.RootElement.GetArrayLength() == 0)
            {
                throw new InvalidDataException("A supplied SDK snapshot must contain the selected project contexts.");
            }
            m_selectedProperties = graph.RootElement[0].GetProperty("GlobalProperties")
                .EnumerateObject()
                .ToDictionary(
                    static property => property.Name,
                    static property => property.Value.GetString()!,
                    StringComparer.OrdinalIgnoreCase
                );
            if (m_selectedProperties.GetValueOrDefault("Configuration") != configuration
                || artifactsPath is not null && m_selectedProperties.GetValueOrDefault("ArtifactsPath") != artifactsPath
            ) {
                throw new InvalidDataException(
                    "Documentation snapshot properties do not match the requested configuration and output owner."
                );
            }
            bool resolved = graph.RootElement[0].GetProperty("Items").TryGetProperty("ReferencePath", out _);
            foreach (JsonElement snapshot in graph.RootElement.EnumerateArray())
            {
                Dictionary<string, string> properties = snapshot.GetProperty("GlobalProperties")
                    .EnumerateObject()
                    .ToDictionary(
                        static property => property.Name,
                        static property => property.Value.GetString()!,
                        StringComparer.OrdinalIgnoreCase
                    );
                if (properties.Count != m_selectedProperties.Count || properties.Any(property => (
                    !m_selectedProperties.TryGetValue(property.Key, out string? value) || value != property.Value
                ))) {
                    throw new InvalidDataException("SDK snapshot roots do not share one effective property context.");
                }
                if (snapshot.GetProperty("Items").TryGetProperty("ReferencePath", out _) != resolved)
                {
                    throw new InvalidDataException("An SDK snapshot cannot mix resolved and unresolved reference contexts.");
                }
                if (resolved && !m_snapshots.TryAdd(Path.GetFullPath(snapshot.GetProperty("Path").GetString()!), snapshot.Clone()))
                {
                    throw new InvalidDataException("A resolved SDK snapshot repeats a project owner.");
                }
            }
            if (resolved
                && selectedProjects is not null
                && selectedProjects.Any(project => !m_snapshots.ContainsKey(Path.GetFullPath(project)))
            ) {
                throw new InvalidDataException("A resolved SDK snapshot is missing a selected documentation owner.");
            }
        }
    }

    internal bool IsExcludedProduct(string project)
    {
        if (m_target is null)
        {
            return false;
        }
        string? target = XDocument.Load(project).Descendants("InnoProductTarget").FirstOrDefault()?.Value;
        return target is not null && !string.Equals(target, m_target, StringComparison.Ordinal);
    }

    internal IReadOnlyList<MetadataReference> GetFrameworkReferences(CancellationToken cancellationToken)
    {
        if (m_frameworkReferences is not null)
        {
            return m_frameworkReferences;
        }
        foreach (string project in (m_selectedProjects is { Count: > 0 }
                                    ? m_selectedProjects
                                    : RepositorySourceInventory.Files(
                                        Path.Combine(m_root, "src", "foundation"),
                                        "*.csproj"
                                    )).Order(StringComparer.Ordinal)
        ) {
            _ = Evaluate(project, frameworkOnly: true, cancellationToken: cancellationToken);
            if (m_frameworkReferences is not null)
            {
                return m_frameworkReferences;
            }
        }
        throw new InvalidDataException("The selected SDK did not provide framework references.");
    }

    internal CSharpCompilation GetCompilation(
        string project,
        CancellationToken cancellationToken
    ) {
        CSharpCompilation compilation = Evaluate(project, cancellationToken: cancellationToken);
        string target = m_outputs[project];
        if (!File.Exists(target))
        {
            throw new InvalidDataException($"Build the selected Documentation project contract before validation: '{target}'.");
        }
        return compilation.AddReferences(
            MetadataReference.CreateFromFile(
                target,
                documentation: File.Exists(Path.ChangeExtension(target, ".xml"))
                               ? new AssemblyDocumentationProvider(Path.ChangeExtension(target, ".xml"))
                               : null
            )
        );
    }

    internal CSharpCompilation GetSourceCompilation(
        string project,
        CancellationToken cancellationToken
    ) {
        CSharpCompilation contract = Evaluate(project, sourceOnly: true, cancellationToken: cancellationToken);
        List<SyntaxTree> trees = [];
        foreach (string source in m_sources[project])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(source))
            {
                throw new InvalidDataException($"The evaluated Documentation source is missing: '{source}'.");
            }
            trees.Add(
                CSharpSyntaxTree.ParseText(
                    File.ReadAllText(source),
                    (CSharpParseOptions)contract.SyntaxTrees.Single().Options,
                    source,
                    cancellationToken: cancellationToken
                )
            );
        }
        return contract.RemoveAllSyntaxTrees()
            .AddSyntaxTrees(trees)
            .WithAssemblyName(Path.GetFileNameWithoutExtension(m_outputs[project]));
    }

    internal string GetSourceInputIdentity(
        string project,
        CSharpCompilation compilation,
        CancellationToken cancellationToken
    ) {
        List<object> sources = [];
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CSharpParseOptions parse = (CSharpParseOptions)tree.Options;
            sources.Add(new
            {
                path = Path.GetRelativePath(m_root, tree.FilePath).Replace('\\', '/'),
                content = Hash(Encoding.UTF8.GetBytes(tree.GetText(cancellationToken).ToString())),
                parse.LanguageVersion,
                parse.Kind,
                parse.DocumentationMode,
                symbols = parse.PreprocessorSymbolNames.ToArray(),
                features = parse.Features.OrderBy(static item => item.Key, StringComparer.Ordinal).ToArray()
            });
        }
        var references = compilation.References.OfType<PortableExecutableReference>().Select(reference => new
        {
            name = Path.GetFileName(reference.FilePath),
            input = m_frozenReferences[reference.FilePath!].identity,
            reference.Properties.Kind,
            reference.Properties.EmbedInteropTypes,
            aliases = reference.Properties.Aliases.ToArray()
        }).ToArray();
        return Hash(
            JsonSerializer.SerializeToUtf8Bytes(new
            {
                project = Path.GetRelativePath(m_root, project).Replace('\\', '/'),
                configuration = m_configuration,
                target = m_target,
                compilation.AssemblyName,
                compilation.Options.OutputKind,
                compilation.Options.AllowUnsafe,
                compilation.Options.NullableContextOptions,
                sources,
                references
            })
        );
    }

    internal static bool HasNoPublicTypes(
        string[] sources,
        CSharpParseOptions parse,
        CancellationToken cancellationToken
    ) {
        foreach (string source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(source))
            {
                throw new InvalidDataException($"The evaluated Documentation source is missing: '{source}'.");
            }
            SyntaxTree tree = CSharpSyntaxTree.ParseText(
                File.ReadAllText(source),
                parse,
                source,
                cancellationToken: cancellationToken
            );
            if (tree.GetDiagnostics(cancellationToken).Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            {
                throw new InvalidDataException($"The evaluated Documentation source has invalid C# syntax: '{source}'.");
            }
            if (tree.GetRoot(cancellationToken).DescendantNodes().Any(static node => node switch
                {
                    BaseTypeDeclarationSyntax type => type.Modifiers.Any(SyntaxKind.PublicKeyword),
                    DelegateDeclarationSyntax type => type.Modifiers.Any(SyntaxKind.PublicKeyword),
                    _ => false
                })
            ) {
                return false;
            }
        }
        return true;
    }

    private PortableExecutableReference FreezeReference(string path)
    {
        if (m_frozenReferences.TryGetValue(path, out FrozenReference? retained))
        {
            return retained.reference;
        }
        byte[] image = File.ReadAllBytes(path);
        string xmlPath = Path.ChangeExtension(path, ".xml");
        byte[]? xml = File.Exists(xmlPath) ? File.ReadAllBytes(xmlPath) : null;
        // Roslyn and the reuse identity consume the very same immutable bytes. A concurrent
        // compiler cannot replace a file between hashing it and lazy metadata/XML inspection.
        PortableExecutableReference reference = MetadataReference.CreateFromImage(
            image,
            filePath: path,
            documentation: xml is null ? null : new AssemblyDocumentationProvider(xmlPath, xml)
        );
        string identity = Hash(Encoding.UTF8.GetBytes(Hash(image) + "\n" + (xml is null ? "absent" : Hash(xml))));
        m_frozenReferences.Add(path, new FrozenReference(reference, identity));
        return reference;
    }

    private CSharpCompilation Evaluate(
        string project,
        bool frameworkOnly = false,
        bool sourceOnly = false,
        CancellationToken cancellationToken = default
    ) {
        if (m_compilations.TryGetValue(project, out CSharpCompilation? compilation))
        {
            return compilation;
        }
        if (m_snapshots.Count == 0)
        {
            string[] projects = (m_selectedProjects is not null
                                 ? m_selectedProjects
                                 : new[] { "src", "entry", "build", "backends", "platforms", "tools", "tests" }
                                     .SelectMany(folder => RepositorySourceInventory.Files(Path.Combine(m_root, folder), "*.csproj"))
                                     .Where(path => !IsExcludedProduct(path) && !RepositorySourceInventory.IsDeclaredTestProject(path)))
                .Append(project)
                .Where(path => !IsExcludedProduct(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)
                .ToArray();
            var batchProperties = new Dictionary<string, string>
            {
                ["DesignTimeBuild"] = "true",
                ["BuildProjectReferences"] = "false",
                ["InnoProductRestore"] = "false",
                ["Configuration"] = m_configuration
            };
            if (m_artifactsPath is not null)
            {
                batchProperties.Add("ArtifactsPath", m_artifactsPath);
            }
            if (m_selectedProperties is not null)
            {
                foreach (KeyValuePair<string, string> property in m_selectedProperties)
                {
                    batchProperties[property.Key] = property.Value;
                }
            }
            // One SDK process resolves the entire requested reference set; no build or native preparation targets run.
            string captured = m_managedProjectGraphCapture.CaptureAsync(
                m_root,
                m_dotnetHost,
                projects,
                batchProperties,
                resolveReferences: true,
                cancellationToken: cancellationToken
            ).GetAwaiter().GetResult();
            using JsonDocument batch = JsonDocument.Parse(captured);
            foreach (JsonElement snapshot in batch.RootElement.EnumerateArray())
            {
                m_snapshots.Add(snapshot.GetProperty("Path").GetString()!, snapshot.Clone());
            }
        }
        JsonElement document = m_snapshots[Path.GetFullPath(project)];
        JsonElement properties = document.GetProperty("Properties");
        string target = properties.GetProperty("TargetPath").GetString()!;
        string[] references = document.GetProperty("Items")
            .GetProperty("ReferencePath")
            .EnumerateArray()
            .Select(static item => item.GetProperty("FullPath").GetString()!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (m_frameworkReferences is null)
        {
            string[] framework = document.GetProperty("Items")
                .GetProperty("ReferencePath")
                .EnumerateArray()
                .Where(static item => (
                    item.TryGetProperty("FrameworkReferenceName", out JsonElement name)
                    && name.GetString() == "Microsoft.NETCore.App"
                ))
                .Select(static item => item.GetProperty("FullPath").GetString()!)
                .ToArray();
            if (framework.Length != 0)
            {
                m_frameworkReferences = framework
                    .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
                    .ToArray();
            }
        }
        if (frameworkOnly)
        {
            return CSharpCompilation.Create("DocumentationFramework", references: m_frameworkReferences);
        }
        string language = properties.GetProperty("LangVersion").GetString()!;
        if (!LanguageVersionFacts.TryParse(language, out LanguageVersion version))
        {
            throw new InvalidDataException(
                $"Documentation project '{project}' selects unsupported C# language version '{language}'. The validator must support that version explicitly."
            );
        }
        var parse = new CSharpParseOptions(
            version,
            preprocessorSymbols:
                properties.GetProperty("DefineConstants").GetString()!.Split(';', StringSplitOptions.RemoveEmptyEntries)
        );
        string[] sources = document.GetProperty("Items")
            .GetProperty("Compile")
            .EnumerateArray()
            .Select(static item => item.GetProperty("FullPath").GetString()!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        // An evaluated source set with no public type declaration cannot expose CLR members.
        // This proves only the empty authored API surface, never product build or generator execution.
        bool referenceFree = sourceOnly && HasNoPublicTypes(sources, parse, cancellationToken);
        if (referenceFree)
        {
            references = [];
        }
        foreach (string reference in references)
        {
            if (!File.Exists(reference))
            {
                throw new FileNotFoundException(
                    $"Documentation project '{project}' requires its evaluated compile reference: '{reference}'. Build this target/configuration before validation.",
                    reference
                );
            }
        }
        NullableContextOptions nullable = properties.GetProperty("Nullable").GetString() switch
        {
            "enable" => NullableContextOptions.Enable,
            "annotations" => NullableContextOptions.Annotations,
            "warnings" => NullableContextOptions.Warnings,
            _ => NullableContextOptions.Disable
        };
        compilation = CSharpCompilation.Create(
            "DocumentationProject",
            [CSharpSyntaxTree.ParseText(string.Empty, parse)],
            references.Select(FreezeReference),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                allowUnsafe: properties.GetProperty("AllowUnsafeBlocks").GetString() == "true",
                nullableContextOptions: nullable
            )
        );
        // Do not let an API-only empty surface replace metadata needed by executable examples.
        if (!referenceFree)
        {
            m_compilations.Add(project, compilation);
        }
        m_outputs[project] = target;
        m_sources[project] = sources;
        return compilation;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed record FrozenReference(
        PortableExecutableReference reference,
        string identity
    );
}
