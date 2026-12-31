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
    /// Creates a path from the project's Assets root, even when called from a plugin.
    /// </summary>
    /// <param name="localPath">
    /// Project-relative path without an Assets prefix, drive, or traversal segments.
    /// </param>
    /// <returns>
    /// A project-owned asset path.
    /// </returns>
    public static AssetPath Project(string localPath) => new(AssetSourceID.project, localPath);

    /// <summary>
    /// Creates a path from the Assets root of the project or plugin containing the calling script.
    /// </summary>
    /// <param name="localPath">
    /// Source-relative path without an Assets prefix, drive, or traversal segments.
    /// </param>
    /// <param name="sourceFile">
    /// Canonical script location supplied by the compiler. Omit this argument at the call site.
    /// </param>
    /// <returns>
    /// The supplied path in the calling script's source, independent of its subdirectory.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The supplied path is rooted or contains traversal segments.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The compiler did not supply a canonical script location.
    /// </exception>
    public static AssetPath Source(
        string localPath,
        [CallerFilePath] string sourceFile = ""
    ) {
        ArgumentNullException.ThrowIfNull(localPath);
        return new AssetPath(Caller(sourceFile).source, localPath);
    }

    /// <summary>
    /// Creates a path relative to the calling script's directory. Use this for files moved or imported with the script.
    /// </summary>
    /// <param name="localPath">
    /// A sibling file or descendant path without a drive or traversal segments.
    /// </param>
    /// <param name="sourceFile">
    /// Canonical script location supplied by the compiler. Omit this argument at the call site.
    /// </param>
    /// <returns>
    /// A path in the same source and directory as the calling script, resolved at compilation.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The supplied path is rooted or contains traversal segments.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The compiler did not supply a canonical script location.
    /// </exception>
    public static AssetPath Relative(
        string localPath,
        [CallerFilePath] string sourceFile = ""
    ) {
        AssetPath caller = Caller(sourceFile);
        var result = new AssetPath(caller.source, localPath);
        int start = caller.localPath.LastIndexOf('/') + 1;
        if (start > 0)
        {
            result.localPath = (caller.localPath[..start] + result.localPath).TrimEnd('/');
        }
        return result;
    }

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

    private static AssetPath Caller(string sourceFile)
    {
        ArgumentNullException.ThrowIfNull(sourceFile);
        if (!sourceFile.Contains(SOURCE_SEPARATOR, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Source-local Asset paths require a compiler-supplied canonical source location.");
        }
        try
        {
            return Parse(sourceFile);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException("The caller's canonical Asset source location is invalid.", exception);
        }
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
