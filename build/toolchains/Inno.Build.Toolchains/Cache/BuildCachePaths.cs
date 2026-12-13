using System;
using System.IO;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

internal sealed class BuildCachePaths
{
    private readonly PathBoundary m_paths = new();

    internal StringComparer comparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal void RequireChild(
        string root,
        string path
    ) {
        if (!Path.IsPathFullyQualified(path) || !IsContained(root, path)
            || comparer.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))
            )
        ) {
            throw new IOException($"Cache path '{path}' is not a child of owner '{root}'.");
        }
        m_paths.RequireUnlinkedPath(root, path);
    }

    internal bool IsContained(
        string root,
        string path
    ) {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".."
               && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
