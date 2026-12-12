using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Inno.Tooling.Architecture;

internal static class EditorUIBoundaryValidator
{
    internal static void Validate(
        string repositoryRoot,
        ICollection<string> failures
    ) {
        string editorRoot = Path.Combine(repositoryRoot, "src/editor");
        var projects = new List<string>(RepositorySourceInventory.Files(editorRoot, "*.csproj"));
        projects.AddRange(RepositorySourceInventory.Files(Path.Combine(repositoryRoot, "src/composition/editor"), "*.csproj"));
        projects.AddRange(RepositorySourceInventory.Files(Path.Combine(repositoryRoot, "src/runtime"), "*.csproj"));
        projects.AddRange(RepositorySourceInventory.Files(Path.Combine(repositoryRoot, "src/composition/player"), "*.csproj"));
        projects.AddRange(RepositorySourceInventory.Files(Path.Combine(repositoryRoot, "platforms"), "Inno.Player.*.csproj"));
        string sdkHost = Path.Combine(repositoryRoot, "build/cli/Inno.Build.Cli/Inno.Build.Cli.csproj");
        if (File.Exists(sdkHost))
        {
            projects.Add(sdkHost);
        }
        string buildEntry = Path.Combine(repositoryRoot, "entry/InnoEngine.Build/InnoEngine.Build.csproj");
        if (File.Exists(buildEntry))
        {
            projects.Add(buildEntry);
        }
        foreach (string path in projects)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            string relative = Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/');
            bool feature = relative.StartsWith("src/editor/features/", StringComparison.Ordinal);
            bool automation = relative.StartsWith("src/editor/automation/", StringComparison.Ordinal);
            bool framework = relative.StartsWith("src/editor/framework/", StringComparison.Ordinal);
            bool panel = relative.StartsWith("src/editor/panels/", StringComparison.Ordinal);
            bool runtime = relative.StartsWith("src/runtime/", StringComparison.Ordinal)
                           || name.StartsWith("Inno.Player.", StringComparison.Ordinal);
            XDocument project = XDocument.Load(path);
            bool independent = feature || automation || framework
                               || name is "Inno.Editor.Project" or "Inno.Editor.Application" or "Inno.Editor.Interactive"
                               || name == "Inno.Editor.ScriptExecution";
            bool buildHost = name is "Inno.Build.Cli" or "InnoEngine.Build";
            if (independent && project.Descendants("PackageReference").Any(IsEditorPresentationReference))
            {
                failures.Add($"{relative}: Editor foundations cannot reference Avalonia or Dock packages.");
            }
            if (buildHost && project.Descendants("PackageReference").Any(IsEditorPresentationReference))
            {
                failures.Add($"{relative}: the headless Build host cannot reference Avalonia or Dock packages.");
            }
            if (runtime && project.Descendants("PackageReference").Any(IsEditorPresentationReference))
            {
                failures.Add($"{relative}: Runtime and Player cannot reference Avalonia or Dock packages.");
            }
            foreach (XElement reference in project.Descendants("ProjectReference"))
            {
                string dependency = Path.GetFileNameWithoutExtension(
                    ((string? )reference.Attribute("Include") ?? string.Empty).Replace('\\', '/')
                );
                if (buildHost && dependency == "Inno.Editor.Avalonia")
                {
                    failures.Add($"{relative}: the headless Build host must use presentation-neutral script contracts.");
                }
                if (runtime && dependency == "Inno.Editor.Avalonia")
                {
                    failures.Add($"{relative}: Runtime and Player cannot reference Editor presentation.");
                }
                if (independent
                    && (dependency == "Inno.Editor.Avalonia"
                        || dependency.StartsWith("Inno.Native.", StringComparison.Ordinal)
                        || dependency.StartsWith("Inno.Editor.Panel.", StringComparison.Ordinal)
                        || dependency == "Inno.Editor.Interactive"
                        || (name != "Inno.Editor.Interactive"
                            && dependency is "Inno.Editor.Application" or "Inno.Shell"))
                ) {
                    failures.Add($"{relative}: Editor feature editing must be presentation-independent; remove {dependency}.");
                }
                if ((feature || framework) && dependency == "Inno.Editor.Automation")
                {
                    failures.Add($"{relative}: Editor authoring services cannot depend on automation transport.");
                }
                if (panel && dependency.StartsWith("Inno.Editor.Panel.", StringComparison.Ordinal))
                {
                    failures.Add(
                        $"{relative}: Panels cannot depend on other Panels; move shared behavior to its feature owner ({dependency})."
                    );
                }
                if (name == "Inno.Build.Cli" && dependency.StartsWith("Inno.Editor.Panel.", StringComparison.Ordinal))
                {
                    string include = (string?)reference.Attribute("Include") ?? string.Empty;
                    string referencedProject = Path.GetFullPath(include.Replace('\\', '/'), Path.GetDirectoryName(path)!);
                    if (!DeclaresScriptingApi(referencedProject))
                    {
                        failures.Add(
                            $"{relative}: the script SDK host must reference API owners instead of transitive Panel carriers ({dependency})."
                        );
                    }
                }
                if (!runtime && name != "Inno.Editor.Interactive"
                    && dependency.StartsWith("Inno.Native.", StringComparison.Ordinal)
                ) {
                    failures.Add($"{relative}: native UI access belongs to platform composition.");
                }
                if (name == "Inno.Editor.Graph"
                    && (dependency.Contains("Shader", StringComparison.Ordinal)
                        || dependency.Contains("Rendering", StringComparison.Ordinal))
                ) {
                    failures.Add($"{relative}: reusable Graph mechanisms cannot depend on Shader or Rendering semantics.");
                }
            }
        }
    }

    private static bool IsEditorPresentationReference(XElement reference)
    {
        string? name = (string?)reference.Attribute("Include");
        return name == "Avalonia"
               || name?.StartsWith("Avalonia.", StringComparison.Ordinal) == true
               || name?.StartsWith("Dock.", StringComparison.Ordinal) == true;
    }

    private static bool DeclaresScriptingApi(string project)
    {
        string manifest = Path.Combine(Path.GetDirectoryName(project)!, "Properties/ScriptingApi.cs");
        if (!File.Exists(manifest))
        {
            return false;
        }
        CompilationUnitSyntax syntax = CSharpSyntaxTree.ParseText(
            File.ReadAllText(manifest),
            new CSharpParseOptions(LanguageVersion.CSharp14)
        ).GetCompilationUnitRoot();
        foreach (AttributeListSyntax list in syntax.AttributeLists)
        {
            if (list.Target?.Identifier.ValueText != "assembly")
            {
                continue;
            }
            foreach (AttributeSyntax attribute in list.Attributes)
            {
                if (attribute.Name.GetLastToken().ValueText is "ScriptingApiExport" or "ScriptingApiExportAttribute")
                {
                    return true;
                }
            }
        }
        return false;
    }
}
