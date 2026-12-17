using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Inno.Tooling.Architecture;

internal sealed class RepositorySourceInventory(string root)
{
    private static readonly FrozenSet<string> EXCLUDED_DIRECTORIES = FrozenSet.ToFrozenSet(
        ["bin", "obj", "Generated", "extern", "artifacts", ".git"],
        StringComparer.OrdinalIgnoreCase
    );

    internal IEnumerable<string> Projects() => Files("*.csproj");

    internal IEnumerable<string> Files(string pattern)
    {
        if (!Directory.Exists(root))
        {
            yield break;
        }
        foreach (string file in Directory.EnumerateFiles(root, pattern))
        {
            yield return file;
        }
        foreach (string directory in Directories())
        {
            foreach (string file in Directory.EnumerateFiles(directory, pattern))
            {
                yield return file;
            }
        }
    }

    internal IEnumerable<string> Directories()
    {
        string? localBenchmarks = File.Exists(Path.Combine(root, "InnoEngine.sln")) ? Path.Combine(root, "benchmark") : null;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count != 0)
        {
            foreach (string child in Directory.EnumerateDirectories(pending.Pop()))
            {
                if (EXCLUDED_DIRECTORIES.Contains(Path.GetFileName(child)) || child == localBenchmarks)
                {
                    continue;
                }
                yield return child;
                pending.Push(child);
            }
        }
    }

    internal static bool IsTestPath(string relative)
        => relative.Replace('\\', '/').StartsWith("tests/", StringComparison.Ordinal);

    internal static bool DeclaresTestSupport(XDocument project)
        => project.Descendants().Any(static item => (
            item.Name.LocalName is "IsTestProject" or "IsTestSupportProject"
            && item.Value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || item.Name.LocalName == "PackageReference"
               && IsTestPackage(item.Attribute("Include")?.Value ?? item.Attribute("Update")?.Value ?? string.Empty)
        ));

    internal static bool IsTestPackage(string package)
        => package.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
           || package.Equals("xunit", StringComparison.OrdinalIgnoreCase)
           || package.StartsWith("xunit.v3", StringComparison.OrdinalIgnoreCase)
           || package.Equals("NUnit", StringComparison.OrdinalIgnoreCase)
           || package.Equals("MSTest.TestFramework", StringComparison.OrdinalIgnoreCase);

    internal static bool IsDeclaredTestProject(string project)
    {
        XElement? declaration = XDocument.Load(project).Descendants("IsTestProject").LastOrDefault();
        // Only explicit unconditional test runners exempt their public test methods; support libraries retain API contracts.
        return declaration?.Attribute("Condition") is null && declaration?.Parent?.Attribute("Condition") is null
               && declaration?.Value.Equals("true", StringComparison.OrdinalIgnoreCase) == true;
    }
}
