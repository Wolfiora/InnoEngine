using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Extensibility.Modules;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptManagedReferenceReader
{
    private readonly PortableManagedLibrary m_library = new();

    internal ScriptManagedReference Capture(
        AssetSourceMount mount,
        string localPath
    ) => Capture(mount.Resolve(localPath), new AssetPath(mount.id, localPath).ToString());

    internal ScriptManagedReference FromPackageAsset(ScriptPackageAsset asset)
        => ReadImage(asset.path, asset.path, asset.image, asset.fingerprint);

    private ScriptManagedReference Capture(
        string fullPath,
        string path
    ) {
        try
        {
            ImmutableArray<byte> image = ImmutableArray.Create(File.ReadAllBytes(fullPath));
            return ReadImage(fullPath, path, image, Convert.ToHexString(SHA256.HashData(image.AsSpan())));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Cannot read managed reference '{path}'. {exception.Message}", exception);
        }
    }

    private ScriptManagedReference ReadImage(
        string fullPath,
        string path,
        ImmutableArray<byte> image,
        string fingerprint
    ) {
        try
        {
            using var reader = new PEReader(image);
            string name = m_library.ReadName(reader, path, Path.GetFileNameWithoutExtension(path));
            MetadataReader metadata = reader.GetMetadataReader();
            return new ScriptManagedReference(
                name,
                fullPath,
                fingerprint,
                image,
                reader.PEHeaders.CoffHeader.Machine,
                metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name)).ToArray()
            );
        }
        catch (BadImageFormatException exception)
        {
            throw new InvalidDataException($"Cannot read managed reference '{path}'. {exception.Message}", exception);
        }
    }
}
