using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Inno.Core.IO;

namespace Inno.Editor.Avalonia;

/// <summary>
/// The current user's most recently opened project directories, newest first, one absolute path per line.
/// </summary>
internal sealed class RecentProjects(string path)
{
    private const int LIMIT = 32;

    internal static string defaultPath
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InnoEngine",
            "Editor",
            "RecentProjects.txt"
        );

    internal IReadOnlyList<string> Read()
    {
        try
        {
            var projects = new List<string>();
            foreach (string line in File.ReadLines(path, Encoding.UTF8))
            {
                if (projects.Count < LIMIT && Path.IsPathFullyQualified(line) && !projects.Contains(line, comparer))
                {
                    projects.Add(line);
                }
            }
            return projects;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The list is a convenience; a project can always be opened by browsing to its directory.
            return [];
        }
    }

    internal void Add(string project) => Write(project, Read(), keep: true);

    internal void Remove(string project) => Write(project, Read(), keep: false);

    private static StringComparer comparer
        => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private void Write(
        string project,
        IReadOnlyList<string> current,
        bool keep
    ) {
        project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        var projects = new List<string>(LIMIT);
        if (keep)
        {
            projects.Add(project);
        }
        foreach (string existing in current)
        {
            if (projects.Count < LIMIT && !comparer.Equals(existing, project))
            {
                projects.Add(existing);
            }
        }
        try
        {
            new CurrentUserDirectory().Ensure(Path.GetDirectoryName(path)!);
            new AtomicFile().WriteAllBytes(path, Encoding.UTF8.GetBytes(string.Join('\n', projects)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Opening a project must not depend on remembering it.
        }
    }
}
