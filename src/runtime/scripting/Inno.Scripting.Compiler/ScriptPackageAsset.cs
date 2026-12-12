using System;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Represents the exact bytes and origin of one SDK-selected managed package assembly.
/// </summary>
public sealed class ScriptPackageAsset
{
    /// <summary>
    /// Captures a managed package image and its content identity.
    /// </summary>
    /// <param name="path">
    /// The original SDK-selected path, used for diagnostics and project projection.
    /// </param>
    /// <param name="image">
    /// The immutable bytes read from the asset by the package resolver.
    /// </param>
    public ScriptPackageAsset(
        string path,
        ImmutableArray<byte> image
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.path = path;
        this.image = image;
        this.fingerprint = Convert.ToHexString(SHA256.HashData(image.AsSpan()));
    }

    /// <summary>
    /// Gets the original SDK-selected path.
    /// </summary>
    public string path { get; }

    /// <summary>
    /// Gets the frozen assembly image.
    /// </summary>
    public ImmutableArray<byte> image { get; }

    /// <summary>
    /// Gets the hexadecimal SHA-256 identity of the frozen image.
    /// </summary>
    public string fingerprint { get; }
}
