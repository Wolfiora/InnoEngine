using System;
using Inno.Assets;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Declares a source suffix that uses the native structured asset codec.
/// </summary>
public abstract class NativeAssetImporter
{
    /// <summary>
    /// Binds a native source extension to the concrete type supplied by the generic importer.
    /// </summary>
    /// <param name="assetType">
    /// Concrete type for validation during discovery and source import.
    /// </param>
    /// <param name="extension">
    /// Source suffix including the leading dot.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The suffix is empty, lacks a leading dot or contains a path separator.
    /// </exception>
    private protected NativeAssetImporter(
        Type assetType,
        string extension
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        if (extension.Length < 2 || extension[0] != '.' || extension.IndexOfAny(['/', '\\']) >= 0)
        {
            throw new ArgumentException("A native source extension beginning with a dot is required.", nameof(extension));
        }
        this.assetType = assetType;
        this.extension = extension;
    }

    /// <summary>
    /// Gets the concrete type to validate before publishing this contribution.
    /// </summary>
    [ScriptingApiIgnore]
    public Type assetType { get; }

    /// <summary>
    /// Gets the source suffix including its leading dot.
    /// </summary>
    public string extension { get; }
}

/// <summary>
/// Registers a native asset type with a protocol identifier declared by <see cref="AssetImporterAttribute"/>.
/// </summary>
/// <typeparam name="TAsset">
/// Concrete asset type stored by this importer.
/// </typeparam>
public abstract class NativeAssetImporter<TAsset> : NativeAssetImporter
    where TAsset : AssetObject
{
    /// <summary>
    /// Creates the declaration for one native format.
    /// </summary>
    /// <param name="extension">
    /// Source suffix including the leading dot.
    /// </param>
    protected NativeAssetImporter(string extension)
        : base(typeof(TAsset), extension) {}
}
