using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using OwnerProject = Inno.Tooling.Architecture.ArchitectureRules.ProjectNode;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Binds the complete handwritten inventory before the build. References come from the source graph and
/// the framework hosting the command, so a previous build cannot supply stale engine symbols.
/// </summary>
internal sealed class SourceOwnershipAnalysis(
    IEnumerable<OwnerProject> projects,
    string root,
    ICollection<OwnershipFinding> findings,
    string configuration
) {
    private readonly Dictionary<OwnerProject, List<SyntaxTree>> m_sources = [];
    private readonly Dictionary<OwnerProject, CSharpCompilation> m_compilations = [];
    private readonly OwnerProject m_unassigned = new(string.Empty, string.Empty, "Unassigned");

    private readonly Dictionary<string, OwnerProject> m_directories = projects
        .Concat(BenchmarkProjects(root))
        .GroupBy(static project => Path.GetDirectoryName(project.path)!, StringComparer.Ordinal)
        .Where(static group => group.Count() == 1)
        .ToDictionary(static group => group.Key, static group => group.Single(), StringComparer.Ordinal);

    internal void Validate(
        IReadOnlyDictionary<string, SyntaxTree> sources,
        CancellationToken cancellationToken
    ) {
        // Test and benchmark code follows R02, but only production sources have an engine worker allocation contract.
        Dictionary<string, SyntaxTree> support = ArchitectureValidator.OwnershipSources(
            root,
            ArchitectureValidator.SUPPORT_ROOTS,
            cancellationToken
        );
        foreach ((string path, SyntaxTree tree) in sources.Concat(support))
        {
            cancellationToken.ThrowIfCancellationRequested();
            OwnerProject project = FindOwner(path);
            if (!m_sources.TryGetValue(project, out List<SyntaxTree>? trees))
            {
                trees = [];
                m_sources.Add(project, trees);
            }
            trees.Add(ParseConfiguration(tree, cancellationToken));
        }

        if (m_sources.Count == 0) return;

        string framework = Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory());
        string platform = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
                          ?? throw new InvalidOperationException("The architecture command requires framework assemblies.");
        MetadataReference[] references = platform
            .Split(Path.PathSeparator)
            .Where(path => string.Equals(Path.GetDirectoryName(path), framework, StringComparison.Ordinal))
            .Select(static path => MetadataReference.CreateFromFile(path))
            .ToArray();
        if (references.Length == 0)
        {
            throw new InvalidOperationException($"No framework assemblies were found at '{framework}'.");
        }

        var evidence = new ManagerLifecycleTests(root);
        Dictionary<string, OwnerProject> byPath = projects.ToDictionary(static owner => owner.relative, StringComparer.Ordinal);
        foreach (OwnerProject project in m_sources.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CSharpCompilation compilation = GetCompilation(project, references);
            var jobs = new JobAllocationRule(compilation, findings);
            var ownership = new StaticOwnershipRule(compilation, findings, evidence, project, byPath);
            foreach (SyntaxTree tree in compilation.SyntaxTrees)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SemanticModel model = compilation.GetSemanticModel(tree);
                ownership.Validate(model, cancellationToken);
                if (!RepositorySourceInventory.IsTestPath(tree.FilePath)
                    && !tree.FilePath.StartsWith("benchmark/", StringComparison.Ordinal)
                    && project.relative != "src/foundation/core/Inno.Core.Jobs/Inno.Core.Jobs.csproj"
                ) {
                    jobs.Validate(model, cancellationToken);
                }
            }
        }
    }

    private OwnerProject FindOwner(string path)
    {
        for (string? directory = Path.GetDirectoryName(path); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (m_directories.TryGetValue(directory, out OwnerProject? project)) return project;
        }
        return m_unassigned;
    }

    private SyntaxTree ParseConfiguration(
        SyntaxTree tree,
        CancellationToken cancellationToken
    ) {
        if (!tree.GetRoot(cancellationToken).ContainsDirectives || configuration == "Release") return tree;

        CSharpParseOptions options = ((CSharpParseOptions)tree.Options).WithPreprocessorSymbols("DEBUG");
        return CSharpSyntaxTree.ParseText(tree.GetText(cancellationToken), options, tree.FilePath, cancellationToken);
    }

    private CSharpCompilation GetCompilation(
        OwnerProject project,
        MetadataReference[] framework
    ) {
        if (m_compilations.TryGetValue(project, out CSharpCompilation? cached)) return cached;

        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true);
        CSharpCompilation compilation = CSharpCompilation.Create(project.name, m_sources[project], framework, options);
        // The project graph reports cycles separately. Publish the local symbols before following references.
        m_compilations.Add(project, compilation);
        foreach (OwnerProject reference in project.references.Where(m_sources.ContainsKey))
        {
            compilation = compilation.AddReferences(GetCompilation(reference, framework).ToMetadataReference());
        }
        m_compilations[project] = compilation;
        return compilation;
    }

    // Benchmarks have their own solution. Keep their partial types in separate compilations.
    private static IEnumerable<OwnerProject> BenchmarkProjects(string root)
        => new RepositorySourceInventory(Path.Combine(root, "benchmark")).Projects()
            .Select(
                path => new OwnerProject(path, Path.GetRelativePath(root, path).Replace('\\', '/'), Path.GetFileNameWithoutExtension(path))
            );
}
