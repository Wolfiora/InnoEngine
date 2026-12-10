using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;

namespace Inno.Editor.Scripting;

internal static class CSharpScriptWorkspace
{
    internal static AdhocWorkspace Create()
    {
        Assembly[] assemblies =
        [
            Assembly.Load("Microsoft.CodeAnalysis.Features"),
            Assembly.Load("Microsoft.CodeAnalysis.CSharp.Features"),
            Assembly.Load("Microsoft.CodeAnalysis.CSharp.Workspaces")
        ];
        return new AdhocWorkspace(MefHostServices.Create(MefHostServices.DefaultAssemblies.Concat(assemblies).Distinct()));
    }

    internal static Solution Read(
        Solution solution,
        string directory,
        CancellationToken cancellationToken
    ) {
        var projects = new Dictionary<string, (ProjectId id, XElement xml)>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(directory, "*.csproj"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            XElement? xml = XDocument.Load(path).Root;
            if (xml is not null && Items(xml, "AdditionalFiles").Any(static item => (
                ((string?)item.Attribute("Include"))?.EndsWith(".i-script-api", StringComparison.Ordinal) == true
            ))) {
                projects.Add(path, (ProjectId.CreateNewId(), xml));
            }
        }
        foreach ((string path, (ProjectId id, XElement xml)) in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileNameWithoutExtension(path);
            string[] defines = Property(xml, "DefineConstants")?.Split(';', StringSplitOptions.RemoveEmptyEntries) ?? [];
            _ = LanguageVersionFacts.TryParse(Property(xml, "LangVersion"), out LanguageVersion version);
            var parse = new CSharpParseOptions(version, DocumentationMode.Parse, preprocessorSymbols: defines);
            var options = new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                allowUnsafe: Property(xml, "AllowUnsafeBlocks") == "true",
                nullableContextOptions: Property(xml, "Nullable") == "enable"
                                        ? NullableContextOptions.Enable
                                        : NullableContextOptions.Disable
            );
            ProjectInfo project = ProjectInfo.Create(
                id,
                VersionStamp.Create(),
                name,
                name,
                LanguageNames.CSharp,
                filePath: path,
                compilationOptions: options,
                parseOptions: parse,
                metadataReferences: Items(xml, "Reference").Concat(Items(xml, "InnoResolvedPackageReference"))
                    .Select(reference => ReadReference(reference, directory))
            );
            solution = solution.AddProject(project);
            foreach (XElement item in Items(xml, "Compile"))
            {
                string source = Path.GetFullPath((string)item.Attribute("Include")!, directory);
                DocumentInfo document = DocumentInfo.Create(
                    DocumentId.CreateNewId(id),
                    Path.GetFileName(source),
                    loader: new FileTextLoader(source, defaultEncoding: null),
                    filePath: source
                );
                solution = solution.AddDocument(document);
            }
        }
        foreach ((_, (ProjectId id, XElement xml)) in projects)
        {
            foreach (XElement item in Items(xml, "ProjectReference"))
            {
                string path = Path.GetFullPath((string)item.Attribute("Include")!, directory);
                if (projects.TryGetValue(path, out (ProjectId id, XElement xml) dependency))
                {
                    solution = solution.AddProjectReference(id, new ProjectReference(dependency.id));
                }
            }
        }
        return solution;
    }

    private static IEnumerable<XElement> Items(
        XElement project,
        string name
    ) => project.Elements("ItemGroup").Elements(name);

    private static string? Property(
        XElement project,
        string name
    ) => project.Elements("PropertyGroup").Elements(name).LastOrDefault()?.Value;

    private static MetadataReference ReadReference(
        XElement reference,
        string directory
    ) {
        string path = Path.GetFullPath(reference.Element("HintPath")!.Value, directory);
        string? documentation = reference.Element("DocumentationFile")?.Value;
        return MetadataReference.CreateFromFile(
            path,
            documentation: documentation is null ? null : XmlDocumentationProvider.CreateFromFile(
                Path.GetFullPath(documentation, directory)
            )
        );
    }
}
