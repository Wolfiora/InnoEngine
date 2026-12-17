using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Inno.Tooling.Architecture;

/// <summary>
/// Checks handwritten C# against the style rulebook and applies its automatic fixes.
/// </summary>
public sealed class StyleCommand
{
    private readonly string m_root;
    private readonly bool m_fix;
    private readonly List<string> m_ruleIDs = [];
    private readonly string? m_pathsFrom;
    private readonly string? m_report;

    private StyleCommand(string[] arguments)
    {
        if (arguments.Length < 2 || arguments[0] is not ("check" or "fix"))
        {
            throw new ArgumentException("Usage: style <check|fix> <root> [--rule ID]... [--paths-from FILE] [--report FILE]");
        }

        m_root = Path.GetFullPath(arguments[1]);
        m_fix = arguments[0] == "fix";
        for (int index = 2; index < arguments.Length; index += 2)
        {
            if (index + 1 >= arguments.Length)
            {
                throw new ArgumentException($"The option '{arguments[index]}' requires a value.");
            }

            string value = arguments[index + 1];
            switch (arguments[index])
            {
                case "--rule":
                    m_ruleIDs.Add(value);
                    break;
                case "--paths-from":
                    m_pathsFrom = value;
                    break;
                case "--report":
                    m_report = value;
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{arguments[index]}'.");
            }
        }
    }

    /// <summary>
    /// Runs <c>check</c> or <c>fix</c> for a repository root.
    /// </summary>
    /// <param name="arguments">
    /// The operation, the repository root, and the optional <c>--rule</c>, <c>--paths-from</c> and <c>--report</c> options.
    /// </param>
    /// <returns>
    /// Zero when no finding and no rejected fix remains; otherwise one. A suppression does not change the result.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The arguments do not name an operation and a repository root, or an option is unknown.
    /// </exception>
    public static int Execute(string[] arguments) => new StyleCommand(arguments).Run();

    private int Run()
    {
        string[] paths = m_pathsFrom is null
                         ? StyleEngine.EnumerateSources(m_root).ToArray()
                         : File.ReadAllLines(m_pathsFrom)
                             .Where(static line => line.Length > 0)
                             .Select(line => Path.Combine(m_root, line))
                             .ToArray();
        StyleReport result = new StyleEngine().Run(m_root, paths, m_ruleIDs, m_fix);
        if (m_report is not null)
        {
            IEnumerable<string> lines = result.findings
                .Select(static finding => $"{finding.rule}\t{finding.path}\t{finding.line}\t{finding.message}")
                .Concat(
                    result.rejections.Select(static rejection => $"REJECTED:{rejection.rule}\t{rejection.path}\t0\t{rejection.reason}")
                )
                .Concat(
                    result.suppressions.Select(
                        static suppression => (
                            $"SUPPRESSED:{suppression.rule}\t{suppression.path}\t{suppression.line}\t{suppression.justification}"
                        )
                    )
                );
            File.WriteAllLines(m_report, lines);
        }

        Console.WriteLine(
            $"Files: {result.files}. Changed: {result.changedFiles}. Findings: {result.findings.Count}. Rejected fixes: {result.rejections.Count}."
        );
        foreach (IGrouping<string, StyleFinding> group in result.findings.GroupBy(static finding => finding.rule))
        {
            Console.WriteLine($"{group.Key}\t{group.Count()}\t{group.Select(static finding => finding.path).Distinct().Count()} files");
        }

        if (result.suppressions.Count > 0)
        {
            Console.WriteLine($"Suppressions: {result.suppressions.Count}.");
            foreach (StyleSuppression suppression in result.suppressions)
            {
                Console.WriteLine($"{suppression.rule}\t{suppression.path}:{suppression.line}\t{suppression.justification}");
            }
        }

        return result.findings.Count == 0 && result.rejections.Count == 0 ? 0 : 1;
    }
}
