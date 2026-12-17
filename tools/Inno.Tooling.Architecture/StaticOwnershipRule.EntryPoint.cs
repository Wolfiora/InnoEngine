using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Inno.Tooling.Architecture;

internal sealed partial class StaticOwnershipRule
{
    // Ownership compilations are libraries. Ask Roslyn for the selected method only for a declared executable target.
    private IMethodSymbol? EntryPoint(CancellationToken cancellationToken)
    {
        if (!File.Exists(project.path)) return null;

        XDocument owner = XDocument.Load(project.path);
        string directory = Path.GetDirectoryName(project.path)!;
        string? importedOutput = null;
        if (project.relative.StartsWith("benchmark/", StringComparison.Ordinal))
        {
            string? import = owner.Root?.Elements("Import")
                .Where(static node => node.Attribute("Condition") is null)
                .Select(static node => (string?)node.Attribute("Project"))
                .FirstOrDefault(static path => Path.GetFileName(path) == "Benchmark.props");
            if (import is not null)
            {
                string path = Path.GetFullPath(import, directory);
                if (File.Exists(path)) importedOutput = Property(XDocument.Load(path), "OutputType");
            }
        }
        // A platform composition project is built as a library for development. The support pack
        // compiles the same sources into a Player using the platform's executable project template.
        if (project.relative.Split('/') is ["platforms", var platform, "player", _, _]
            && Property(owner, "InnoGeneratePlayerComposition") == "true"
        ) {
            DirectoryInfo? root = Directory.GetParent(directory)?.Parent;
            if (root is null) return null;

            string path = Path.Combine(root.FullName, "build", "Inno.Build." + platform, "Templates", platform + "Player.project.xml");
            if (!File.Exists(path)) return null;
            owner = XDocument.Load(path);
            if (Property(owner, "AssemblyName") != project.name || Property(owner, "InnoGeneratePlayerComposition") != "true")
            {
                return null;
            }
        }
        OutputKind? kind = (Property(owner, "OutputType") ?? importedOutput) switch
        {
            "Exe" => OutputKind.ConsoleApplication,
            "WinExe" => OutputKind.WindowsApplication,
            _ => null
        };
        if (kind is null) return null;

        string? startup = Property(owner, "StartupObject");
        CSharpCompilationOptions options = compilation.Options.WithOutputKind(kind.Value).WithMainTypeName(startup);
        IMethodSymbol? entry = compilation.WithOptions(options).GetEntryPoint(cancellationToken);
        if (entry?.DeclaringSyntaxReferences is not [var declaration]) return null;

        return compilation.GetSemanticModel(declaration.SyntaxTree)
            .GetDeclaredSymbol(declaration.GetSyntax(cancellationToken), cancellationToken) as IMethodSymbol;
    }

    private static string? Property(
        XDocument project,
        string name
    ) => project.Root?.Elements("PropertyGroup")
        .Where(static group => group.Attribute("Condition") is null)
        .Elements(name)
        .LastOrDefault(static item => item.Attribute("Condition") is null)?.Value.Trim();
}
