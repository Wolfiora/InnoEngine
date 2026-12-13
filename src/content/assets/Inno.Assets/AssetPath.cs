using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Inno.Assets;

/// <summary>
/// Addresses one asset without conflating isolated source mounts.
/// </summary>
public record struct AssetPath
{
    private const string SOURCE_SEPARATOR = "::";

    /// <summary>
    /// Creates an asset path.
    /// </summary>
    /// <param name="source">
    /// Owning source mount.
    /// </param>
    /// <param name="localPath">
    /// Source-local path using forward slashes.
    /// </param>
    public AssetPath(
        AssetSourceID source,
        string localPath
    ) {
        if (!source.isValid)
        {
            throw new ArgumentException("An asset source ID must be valid.", nameof(source));
        }
        this.source = source;
        this.localPath = NormalizeLocalPath(localPath);
    }

    /// <summary>
    /// Gets or sets the owning source mount.
    /// </summary>
    public AssetSourceID source { get; set; }

    /// <summary>
    /// Gets or sets the source-local path.
    /// </summary>
    public string localPath { get; set; }

    /// <summary>
    /// Gets whether the source and local path are valid.
    /// </summary>
    public readonly bool isValid => source.isValid && localPath is not null;

    /// <summary>
    /// Formats this value as a human-readable representation.
    /// </summary>
    /// <returns>
    /// The human-readable representation of this value.
    /// </returns>
    public override readonly string ToString()
        => source == AssetSourceID.project
           ? localPath ?? string.Empty
           : $"{source}{SOURCE_SEPARATOR}{localPath}";

    /// <summary>
    /// Rebases the local path relative to the Asset source that owns the calling script.
    /// </summary>
    /// <param name="sourceFile">
    /// The compiler-supplied canonical Asset path of the calling source file; callers normally omit it.
    /// </param>
    /// <returns>
    /// A mount-qualified path that follows the script from Project development into an installed Plugin.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The caller does not provide a canonical source location produced by the scripting compiler.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The local path or source location is null.
    /// </exception>
    public readonly AssetPath WithCallerSource([CallerFilePath] string sourceFile = "")
    {
        ArgumentNullException.ThrowIfNull(localPath);
        ArgumentNullException.ThrowIfNull(sourceFile);
        if (!sourceFile.Contains("::", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Source-local Asset paths require a compiler-supplied canonical source location.");
        }
        AssetSourceID callerSource;
        try
        {
            callerSource = AssetPath.Parse(sourceFile).source;
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException("The caller's canonical Asset source location is invalid.", exception);
        }
        return new AssetPath(callerSource, localPath);
    }

    /// <summary>
    /// Creates a path in the writable project source.
    /// </summary>
    /// <param name="localPath">
    /// The local path text validated by the project operation.
    /// </param>
    /// <returns>
    /// A project-owned asset path.
    /// </returns>
    public static AssetPath Project(string localPath) => new(AssetSourceID.project, localPath);

    /// <summary>
    /// Parses a canonical path, treating an unqualified value as project-owned.
    /// </summary>
    /// <param name="value">
    /// Canonical or project-local path.
    /// </param>
    /// <returns>
    /// The isolated asset path.
    /// </returns>
    public static AssetPath Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        int separator = value.IndexOf(SOURCE_SEPARATOR, StringComparison.Ordinal);
        return separator < 0
               ? Project(value)
               : new AssetPath(new AssetSourceID(value[..separator]), value[(separator + SOURCE_SEPARATOR.Length)..]);
    }

    private static string NormalizeLocalPath(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (Path.IsPathRooted(value)
            || value.StartsWith("/", StringComparison.Ordinal)
            || value.StartsWith('\\')
            || value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':'
        ) {
            throw new ArgumentException("An asset path must be source-relative.", nameof(value));
        }
        string path = value.Replace('\\', '/').Trim();
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }
        path = path.Trim('/');
        if (path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(static segment => segment is "." or "..")
        ) {
            throw new ArgumentException("An asset path cannot contain traversal segments.", nameof(value));
        }
        return path;
    }
}
