using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Resolves manager lifetime declarations to the xUnit methods whose execution must be present in validation evidence.
/// </summary>
/// <param name="root">
/// The absolute engine checkout containing the manager and its test project.
/// </param>
public sealed class ManagerLifecycleTests(string root)
{
    private readonly Dictionary<string, Dictionary<string, List<string>>> m_classes = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the required fully qualified test methods by repository-relative test project.
    /// </summary>
    /// <param name="sources">
    /// The repository-relative production C# inputs covered by the validation plan.
    /// </param>
    /// <returns>
    /// The methods whose passing results must accompany each selected test owner.
    /// </returns>
    public Dictionary<string, string[]> Resolve(IEnumerable<string> sources)
    {
        var required = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string source in sources)
        {
            string text = File.ReadAllText(Path.Combine(root, source));
            if (!text.Contains("<lifetime", StringComparison.Ordinal)) continue;

            foreach (TypeDeclarationSyntax type in CSharpSyntaxTree.ParseText(text)
                .GetRoot()
                .DescendantNodes()
                .OfType<TypeDeclarationSyntax>()
            ) {
                foreach ((_, string tests) in Declarations(type))
                {
                    foreach ((string project, List<string> methods) in Find(tests))
                    {
                        if (!required.TryGetValue(project, out HashSet<string>? selected))
                        {
                            selected = new HashSet<string>(StringComparer.Ordinal);
                            required.Add(project, selected);
                        }
                        selected.UnionWith(methods);
                    }
                }
            }
        }
        return required.ToDictionary(
            static pair => pair.Key,
            static pair => pair.Value.Order(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal
        );
    }

    internal IEnumerable<(string scope, string tests)> Declarations(TypeDeclarationSyntax type)
    {
        foreach (SyntaxTrivia trivia in type.GetLeadingTrivia())
        {
            if (trivia.GetStructure() is not DocumentationCommentTriviaSyntax documentation) continue;

            foreach (XmlEmptyElementSyntax element in documentation.DescendantNodes().OfType<XmlEmptyElementSyntax>())
            {
                if (element.Name.ToString() != "lifetime" || element.ContainsDiagnostics) continue;

                string Attribute(string name)
                    => element.Attributes.OfType<XmlTextAttributeSyntax>()
                        .FirstOrDefault(attribute => attribute.Name.ToString() == name)?.TextTokens.ToString() ?? string.Empty;

                yield return (Attribute("scope"), Attribute("tests"));
            }
        }
    }

    internal Dictionary<string, List<string>> Find(string name)
    {
        if (m_classes.TryGetValue(name, out Dictionary<string, List<string>>? existing)) return existing;

        var matches = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        m_classes.Add(name, matches);
        if (string.IsNullOrWhiteSpace(name)) return matches;

        string className = name.Split('.').Last();
        foreach (string file in new RepositorySourceInventory(Path.Combine(root, "tests")).Files("*.cs"))
        {
            string source = File.ReadAllText(file);
            if (!source.Contains(className, StringComparison.Ordinal)) continue;

            SyntaxNode syntax = CSharpSyntaxTree.ParseText(source).GetRoot();
            foreach (ClassDeclarationSyntax type in syntax.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                string prefix = string.Join('.', type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(ns => ns.Name));
                if ($"{prefix}.{type.Identifier.ValueText}" != name) continue;

                string? project = TestProject(file);
                if (project is null) continue;

                foreach (MethodDeclarationSyntax method in type.Members.OfType<MethodDeclarationSyntax>())
                {
                    if (!method.AttributeLists.SelectMany(static list => list.Attributes)
                        .Any(
                            static attribute => (
                                attribute.Name.GetLastToken().ValueText is "Fact"
                                or "Theory"
                                or "FactAttribute"
                                or "TheoryAttribute"
                            )
                        )
                    ) {
                        continue;
                    }
                    if (!matches.TryGetValue(project, out List<string>? methods))
                    {
                        methods = [];
                        matches.Add(project, methods);
                    }
                    methods.Add($"{name}.{method.Identifier.ValueText}");
                }
            }
        }
        return matches;
    }

    private string? TestProject(string file)
    {
        for (string? folder = Path.GetDirectoryName(file); folder is not null && folder != root; folder = Path.GetDirectoryName(folder))
        {
            string[] projects = Directory.GetFiles(folder, "*.csproj");
            if (projects.Length == 0) continue;

            return projects.Length == 1 && RepositorySourceInventory.IsDeclaredTestProject(projects[0])
                   ? Path.GetRelativePath(root, projects[0]).Replace('\\', '/')
                   : null;
        }
        return null;
    }
}
