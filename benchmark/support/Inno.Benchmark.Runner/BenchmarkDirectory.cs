using System;
using System.IO;

namespace Inno.Benchmark.Runner;

/// <summary>
/// Owns one benchmark fixture's temporary directory until the fixture releases its resources.
/// </summary>
public sealed class BenchmarkDirectory : IDisposable
{
    private bool m_disposed;

    /// <summary>
    /// Creates a unique directory under the selected family of benchmark runs.
    /// </summary>
    /// <param name="name">
    /// A single directory name identifying the benchmark family.
    /// </param>
    public BenchmarkDirectory(string name)
    {
        ValidateName(name);

        this.root = Path.Combine(Path.GetTempPath(), "InnoBenchmarks", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    /// <summary>
    /// Gets the absolute path owned by this fixture.
    /// </summary>
    public string root { get; }

    /// <summary>
    /// Removes a previous iteration's output without deleting unrelated data in the fixture.
    /// </summary>
    /// <param name="name">
    /// A single directory name beneath the root.
    /// </param>
    public void ClearSubdirectory(string name)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ValidateName(name);

        Delete(Path.Combine(root, name));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed) return;

        Delete(root);
        m_disposed = true;
    }

    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name is "." or ".."
            || name.EndsWith(' ')
            || Path.GetFileName(name) != name
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
        ) {
            throw new ArgumentException($"Expected a single directory name, received '{name}'.", nameof(name));
        }
    }

    private static void Delete(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
